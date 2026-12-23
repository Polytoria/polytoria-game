// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Datamodel.Data;
using Polytoria.Networking;
using Polytoria.Scripting;
using Polytoria.Shared;
using Polytoria.Client.Networking;
using Polytoria.Utils;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace Polytoria.Datamodel;

[Abstract]
public partial class Physical : Dynamic
{
	public const float MinMass = 0.01f;
	private static readonly Dictionary<CollisionObject3D, Physical> _bodyToPhysical = [];
	private static readonly Dictionary<Node, Physical> _proxyToPhysical = [];
	private static readonly ConditionalWeakTable<CollisionShape3D, RemoteLinkConfig> _remoteLinkConfigs = [];
	private static readonly ConditionalWeakTable<CollisionShape3D, TrackedNodesState> _trackedNodes = [];

	private sealed class RemoteLinkConfig
	{
		public Node? Target;
		public Vector3 Offset = Vector3.Zero;
		public Vector3 Scale = Vector3.One;
		public bool HasOffset;
	}

	private sealed class TrackedNodesState
	{
		public List<Node> TouchAreaNodes { get; } = [];
		public List<Node> CollisionSyncNodes { get; } = [];
		public CollisionShape3D? DirectAreaShape;
	}

	private const float TouchedGapCheck = 20f;
	private const double TouchEndDelay = 0.1;
	private const double LateMotionWindow = 0.5;
	private const float NetGainNearDistance = 6f;
	private bool _anchored = true;
	private bool _canCollide = true;
	private uint _collisionLayers = 1, _collisionMask = 1;
	private Vector3 _velocity = Vector3.Zero;
	private Vector3 _angularVelocity = Vector3.Zero;
	private uint _rayPassthrough = 0;

	private bool _netEnsureTouchArea = false;

	private CollisionObject3D? _registeredCollisionBody;
	private CollisionObject3D? _appliedLayersBody;
	private uint _appliedLayers, _appliedMask;

	private int _touchedListenerCount = 0;
	private bool _canTouch = false;

	private readonly Dictionary<Physical, int> _touchContacts = [];
	private readonly Dictionary<Physical, ulong> _touchEnding = [];
	private ulong _touchEndCount = 0;

	public List<CollisionShape3D> CollisionShapes = [];
	public List<CollisionShape3D> AreaCollisionShapes = [];
	public List<CollisionShape3D> CollisionRootShapes = [];
	private readonly HashSet<CollisionShape3D> _pendingAreaShapes = [];

	private PTSignal<Physical>? _touched;
	private PTSignal<Physical>? _touchEnded;
	private PTSignal? _mouseEnter;
	private PTSignal? _mouseExit;
	private PTSignal<Player>? _clicked;

	// Set from Init to PreDelete, connections made outside of that do not affect the touch area
	private bool _countsTouchListeners = false;

	[ScriptProperty, IgnoreCleanup] public PTSignal<Physical> Touched => _touched ??= CreateTouchSignal();
	[ScriptProperty, IgnoreCleanup] public PTSignal<Physical> TouchEnded => _touchEnded ??= CreateTouchSignal();
	[ScriptProperty, IgnoreCleanup] public PTSignal MouseEnter => _mouseEnter ??= new();
	[ScriptProperty, IgnoreCleanup] public PTSignal MouseExit => _mouseExit ??= new();
	[ScriptProperty, IgnoreCleanup] public PTSignal<Player> Clicked => _clicked ??= CreateClickSignal();

	public event Action<CollisionShape3D>? CollisionShapeAdded;
	public event Action<CollisionShape3D>? CollisionShapeRemoved;

	internal Area3D? PhysicalArea { get; private set; }

	[SyncVar]
	public bool NetEnsureTouchArea
	{
		get => _netEnsureTouchArea;
		set
		{
			_netEnsureTouchArea = value;

			if (_netEnsureTouchArea)
			{
				EnsureTouchArea();
			}
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public virtual bool Anchored
	{
		get => _anchored;
		set
		{
			if (_anchored == value)
			{
				return;
			}

			bool oldVal = _anchored;
			_anchored = value;
			AnchoredChangedAt = World.LocalClock;
			Root?.Network?.TransformSync.Ownership.Update(this);

			if (oldVal != _anchored)
			{
				UpdateFreeze();
			}

			if (_anchored)
			{
				if (this is RigidBody && Root != null && Root.Network != null && Root.Network.IsServer && NetTransformAuthority != 1)
				{
					AssignNetworkOwner(1);
				}
				SendRestNetTransform();
			}

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public virtual bool CanCollide
	{
		get => _canCollide;
		set
		{
			if (_canCollide == value)
			{
				return;
			}

			_canCollide = value;

			UpdateCollision();

			OnPropertyChanged();
		}
	}

	internal double AnchoredChangedAt { get; private set; } = double.MinValue;

	[Editable(CustomPropertyControl = "Bitmap32"), ScriptProperty]
	public virtual uint CollisionLayers
	{
		get => _collisionLayers;
		set
		{
			if (_collisionLayers == value)
			{
				return;
			}

			_collisionLayers = value;

			UpdateCollision();

			OnPropertyChanged();
		}
	}

	[Editable(CustomPropertyControl = "Bitmap32"), ScriptProperty]
	public virtual uint CollisionMask
	{
		get => _collisionMask;
		set
		{
			if (_collisionMask == value)
			{
				return;
			}

			_collisionMask = value;

			UpdateCollision();

			OnPropertyChanged();
		}
	}

	protected virtual uint GetAppliedCollisionLayers()
	{
		return _collisionLayers;
	}

	protected void ApplyCollisionObjectLayers()
	{
		CollisionObject3D? collisionObject3D = GetCollisionObject();
		if (collisionObject3D == null)
		{
			return;
		}

		uint layers = GetAppliedCollisionLayers();
		if (_appliedLayersBody == collisionObject3D && _appliedLayers == layers && _appliedMask == _collisionMask)
		{
			return;
		}

		_appliedLayersBody = collisionObject3D;
		_appliedLayers = layers;
		_appliedMask = _collisionMask;
		collisionObject3D.CollisionLayer = layers;
		collisionObject3D.CollisionMask = _collisionMask;
	}

	internal void UpdateFreeze()
	{
		bool finalVal = _anchored;

		if (Root != null && Root.Network != null)
		{
			if (Root.SessionType == World.SessionTypeEnum.Creator || !Root.IsLoaded)
			{
				finalVal = true;
			}

			// Freeze the object on non physics authority
			if (Root.SessionType == World.SessionTypeEnum.Client &&
				(Root.Network.LocalPeerID != NetTransformAuthority || IsNetGaining) && !IsNetBridging && ExistInNetwork)
			{
				finalVal = true;
			}

			if (IsHidden)
			{
				finalVal = true;
			}
		}

		ApplyFreeze(finalVal);

		if (Root != null && Root.Network != null)
		{
			// Ignore player
			if (Root.Network.IsServer && this is not Player)
			{
				AutoUpdateNetTransform = finalVal;
			}
		}

		UpdatePhysicsTick();
	}

	protected void UpdatePhysicsTick()
	{
		if (OverridePhysicsProcess) return;

		SetPhysicsProcess(!_anchored && !IsAsleep && !IsFrozen);
	}

	internal virtual bool IsFrozen => false;

	protected virtual void ApplyFreeze(bool to) { }

	internal void UpdateCollision()
	{
		if (IsDeleted) return;

		ApplyCollisionObjectLayers();

		if (OverrideCanCollide)
		{
			SetCollisionDisabled(!OverrideCanCollideTo);
			return;
		}

		// Set each collision
		if (!IsHidden)
		{
			// Stop collision override if player's not ready
			if (this is Player plr && !plr.IsReady) { return; }
			bool setTo = !_canCollide;

#if CREATOR
			if (Root != null && Root.SessionType == World.SessionTypeEnum.Creator)
			{
				setTo = false;
			}
#endif

			SetCollisionDisabled(setTo);

			if (setTo)
			{
				// Ensure touch area on non collide-able physicals, so other can still detect this object
				EnsureTouchArea();
			}
		}
		else
		{
			SetCollisionDisabled(true);
		}

#if CREATOR
		RefreshCreatorBound();
#endif
	}

	internal void SetCollisionDisabled(bool disabled)
	{
		foreach (CollisionShape3D c in CollisionShapes.ToArray())
		{
			if (!Node.IsInstanceValid(c)) continue;
			c.Disabled = disabled;
		}
	}

	[Editable, ScriptProperty, SyncVar(Unreliable = true, AllowAuthorWrite = true)]
	public virtual Vector3 Velocity
	{
		get
		{
			if (this is NPC npc)
			{
				return npc.CharacterVelocity;
			}

			return _velocity;
		}
		set
		{
			_velocity = value;

			var setto = _velocity;

			if (this is Player plr)
			{
				plr.LastVelocity = _velocity;
			}

			if (this is NPC npc)
			{
				npc.CharacterVelocity = setto;
			}

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, SyncVar(Unreliable = true, AllowAuthorWrite = true)]
	public virtual Vector3 AngularVelocity
	{
		get
		{
			return _angularVelocity;
		}
		set
		{
			_angularVelocity = value;
			OnPropertyChanged();
		}
	}

	[Editable(CustomPropertyControl = "Bitmap32"), ScriptProperty]
	public uint RayPassthrough
	{
		get => _rayPassthrough;
		set
		{
			_rayPassthrough = value;
			OnPropertyChanged();
		}
	}

	public Physical? PhysicalRoot { get; private set; }

	internal bool OverrideCanCollide = false;
	internal bool OverrideCanCollideTo = false;
	internal bool OverridePhysicsProcess = false;
	internal virtual bool IsAsleep => false;

	public override void HiddenChanged(bool to)
	{
		UpdateCollision();
		UpdateFreeze();

		if (!to && PhysicalArea != null)
		{
			// create pending shapes
			foreach (var shape in _pendingAreaShapes.ToArray())
			{
				if (Node.IsInstanceValid(shape))
					CreateAreaShape(shape);
			}

			_pendingAreaShapes.Clear();
		}

		foreach (CollisionShape3D c in AreaCollisionShapes)
		{
			c.Disabled = to;
		}

		base.HiddenChanged(to);
	}

	public override void EnterTree()
	{
		Physical? oldRoot = PhysicalRoot;
		bool wasHidden = IsHidden;
		PhysicalRoot = null;
		Instance? current = Parent;

		// Find physical until parent is not physical (top physical as root)
		while (current != null)
		{
			Type ct = current.GetType();

			if (current is Physical pr)
			{
				PhysicalRoot = pr;
			}
			else
			{
				break;
			}

			if (ct.IsDefinedCached(typeof(PhysicalRootStopAttribute), false))
			{
				break;
			}

			current = current.Parent;
		}

		base.EnterTree();
		Weld.OnPartMoved(this);

		if (PhysicalRoot == null && oldRoot == null && IsHidden == wasHidden) return;

		foreach (CollisionShape3D item in CollisionShapes.ToArray())
		{
			PostCollisionShapeUpdate(item);
		}
	}

	public override void Init()
	{
		_countsTouchListeners = true;

		base.Init();

		ApplyFreeze(true);

		_proxyToPhysical[GDNode] = this;

		if (this is Entity e)
		{
			e.GDRigidBody.GravityScale = 2;
		}

		if (Root != null)
		{
			if (Root.IsLoaded)
			{
				OnRootReady();
			}
			else
			{
				Root.Loaded.Once(OnRootReady);
			}
		}
	}

	public override void PreDelete()
	{
		Root?.Network?.TransformSync.Ownership.Remove(this);
		Root?.Network?.TransformSync.EndBridge(this, false);
		ClearCollisionBody();
		Root?.Loaded.Disconnect(OnRootReady);
		// _proxyToPhysical.Remove(PhysicalArea);
		if (GDNode != null)
		{
			_proxyToPhysical.Remove(GDNode);
		}

		if (PhysicalArea != null)
		{
			_proxyToPhysical.Remove(PhysicalArea);

			PhysicalArea.AreaEntered -= AreaEntered;
			PhysicalArea.AreaExited -= AreaExited;

			PhysicalArea.BodyShapeEntered -= BodyShapeEntered;
			PhysicalArea.BodyShapeExited -= BodyShapeExited;

			if (Node.IsInstanceValid(PhysicalArea))
			{
				PhysicalArea.QueueFree();
			}

			PhysicalArea = null;
		}

		if (PhysicalRoot != null)
		{
			// These shapes sit in the nodes of the root, which can outlive this object
			ClearCollisionShapes();
		}

		AreaCollisionShapes.Clear();
		CollisionRootShapes.Clear();
		CollisionShapes.Clear();
		_touchContacts.Clear();
		_touchEnding.Clear();

		_countsTouchListeners = false;

		_touched?.Subscribed -= OnTouchSubscribed;
		_touched?.Unsubscribed -= OnTouchUnsubscribed;

		_clicked?.Subscribed -= OnClickSubscribed;
		_clicked?.Subscribed -= OnTouchSubscribed;
		_clicked?.Unsubscribed -= OnTouchUnsubscribed;

		_touchEnded?.Subscribed -= OnTouchSubscribed;
		_touchEnded?.Unsubscribed -= OnTouchUnsubscribed;

		base.PreDelete();
	}

	public override void Ready()
	{
		RefreshCollisionBody();

		foreach (CollisionShape3D shape in CollisionShapes.ToArray())
		{
			AttachCollisionShape(shape);
			EnsureRemoteTransform(shape);
		}

		UpdateCollision();
		UpdateFreeze();
		base.Ready();

		if (this is RigidBody && Root != null && Root.Network != null && Root.Network.IsServer)
		{
			Root.Network.TransformSync.Ownership.Add(this);
		}
	}

	private CollisionObject3D? GetCollisionObject()
	{
		return GDNode as CollisionObject3D;
	}

	private void RefreshCollisionBody()
	{
		CollisionObject3D? body = GetCollisionObject();
		if (_registeredCollisionBody == body)
			return;

		if (_registeredCollisionBody != null)
		{
			_bodyToPhysical.Remove(_registeredCollisionBody);
		}

		_registeredCollisionBody = body;

		if (body != null)
		{
			_bodyToPhysical[body] = this;
		}
	}

	private void ClearCollisionBody()
	{
		if (_registeredCollisionBody != null)
		{
			_bodyToPhysical.Remove(_registeredCollisionBody);
			_registeredCollisionBody = null;
		}
	}

	public static Physical? GetPhysicalFromBody(CollisionObject3D body)
	{
		if (_bodyToPhysical.TryGetValue(body, out Physical? val)) return val;
		return null;
	}

	private PTSignal<Physical> CreateTouchSignal()
	{
		PTSignal<Physical> signal = new();
		signal.Subscribed += OnTouchSubscribed;
		signal.Unsubscribed += OnTouchUnsubscribed;
		return signal;
	}

	private PTSignal<Player> CreateClickSignal()
	{
		PTSignal<Player> signal = new();
		signal.Subscribed += OnClickSubscribed;
		signal.Subscribed += OnTouchSubscribed;
		signal.Unsubscribed += OnTouchUnsubscribed;
		return signal;
	}

	private protected override void DisconnectSignals()
	{
		base.DisconnectSignals();
		_touched?.DisconnectAll();
		_touchEnded?.DisconnectAll();
		_mouseEnter?.DisconnectAll();
		_mouseExit?.DisconnectAll();
		_clicked?.DisconnectAll();
	}

	private void OnTouchSubscribed()
	{
		if (!_countsTouchListeners) return;

		_touchedListenerCount++;
		EnableCanTouch();
	}

	private void OnTouchUnsubscribed()
	{
		if (!_countsTouchListeners) return;

		_touchedListenerCount--;
		if (_touchedListenerCount <= 0)
		{
			DisableCanTouch();
		}
	}

	private void OnClickSubscribed()
	{
		if (!_countsTouchListeners) return;

		NetEnsureTouchArea = true;
	}

	private void OnRootReady()
	{
		UpdateFreeze();
	}

	internal void EnableCanTouch()
	{
		EnsureTouchArea();

		if (!_canTouch)
		{
			_canTouch = true;
			PT.CallDeferred(() =>
			{
				PhysicalArea?.Monitoring = _canTouch;
			});
		}
	}

	internal void DisableCanTouch()
	{
		if (_canTouch)
		{
			_canTouch = false;
			PT.CallDeferred(() =>
			{
				PhysicalArea?.Monitoring = _canTouch;
			});
		}
	}

	protected void UpdateVelocityInternal(Vector3 vel)
	{
		_velocity = vel;
	}

	public override void PhysicsProcess(double delta)
	{
		if (Root == null || Root.Network == null) { return; }

		bool localSim = NetTransformAuthority == Root.Network.LocalPeerID || !ExistInNetwork;

		// Sync if has authority and not anchored, if so. sync in interval
		bool sample = NetTransformAuthority == Root.Network.LocalPeerID && !Anchored && !OverrideNetworkTransform && !IsNetGaining &&
			Engine.GetPhysicsFrames() % NetworkTransformSync.TickSteps == 0;
		bool markMoved = localSim && !Anchored && Root.Bridge != null && this is Part;
		bool moveChildren = localSim && !Anchored && !Root.Network.IsServer && Children.Count > 0;

		if ((sample || markMoved || moveChildren) && !IsAsleep)
		{
			if (moveChildren) QueueTransformUpdate();
			if (sample) UpdateNetTransform();
			if (markMoved && this is Part part) Root.Bridge?.MarkMoved(part);
		}
		base.PhysicsProcess(delta);
	}

	internal bool NetworkOwnershipAuto { get; set; } = true;
	internal double LastServerPush { get; private set; } = double.MinValue;

	[ScriptMethod]
	public void SetNetworkAuthority(Player? plr)
	{
		if (!Root.Network.IsServer) throw new InvalidOperationException("Set authority can only be called from server");
		NetworkOwnershipAuto = false;
		AssignNetworkOwner(GetOwnerPeerID(plr));
	}

	[ScriptMethod]
	public void SetNetworkOwner(Player? plr)
	{
		CheckNetworkOwnershipCall();
		NetworkOwnershipAuto = false;
		AssignNetworkOwner(GetOwnerPeerID(plr));
	}

	private int GetOwnerPeerID(Player? plr)
	{
		return plr != null && !plr.IsDeleted && Root.Players.GetPlayerFromPeerID(plr.PeerID) == plr ? plr.PeerID : 1;
	}

	[ScriptMethod]
	public Player? GetNetworkOwner()
	{
		Player? owner = Root.Players.GetPlayerFromPeerID(NetTransformAuthority);
		if (owner != null || Root.Network.IsServer) return owner;
		foreach (Player plr in Root.Players.GetPlayers())
		{
			if (plr.PeerID == NetTransformAuthority) return plr;
		}
		return null;
	}

	[ScriptMethod]
	public void SetNetworkOwnershipAuto()
	{
		CheckNetworkOwnershipCall();
		NetworkOwnershipAuto = true;
	}

	[ScriptMethod]
	public bool GetNetworkOwnershipAuto()
	{
		if (!Root.Network.IsServer) throw new InvalidOperationException("Network ownership can only be read from the server");
		return NetworkOwnershipAuto;
	}

	[ScriptMethod]
	public bool CanSetNetworkOwnership()
	{
		return Root.Network.IsServer && !Anchored && this is RigidBody;
	}

	private void CheckNetworkOwnershipCall()
	{
		if (!Root.Network.IsServer) throw new InvalidOperationException("Network ownership can only be set from the server");
		if (Anchored) throw new InvalidOperationException("Network ownership cannot be set on anchored parts");
		if (this is not RigidBody) throw new InvalidOperationException("Network ownership can only be set on parts");
	}

	internal void AssignNetworkOwner(int peerID)
	{
		Vector3 linear = Vector3.Zero;
		Vector3 angular = Vector3.Zero;
		bool changed = peerID != NetTransformAuthority;
		if (peerID != 1 && changed && Root.Network.IsServer)
		{
			var bridge = Root.Network.TransformSync.StartBridge(this);
			linear = bridge.Velocity;
			angular = bridge.AngularVelocity;
		}
		else if (peerID == 1 && Root.Network.IsServer)
		{
			Root.Network.TransformSync.EndBridge(this, false);
		}
		NetTransformAuthority = peerID;
		if (peerID != 1 && changed)
		{
			RpcId(peerID, nameof(NetGivenAuthority), linear, angular);
		}

		// if is RigidBody, give authority to child too
		if (this is RigidBody)
		{
			foreach (var item in GetChildren())
			{
				if (item is Physical phy)
				{
					phy.AssignNetworkOwner(peerID);
				}
			}
		}
	}

	[NetRpc(AuthorityMode.Server, TransferMode = TransferMode.Reliable)]
	private void NetGivenAuthority(Vector3 linear, Vector3 angular)
	{
		if (NetTransformAuthority == Root.Network.LocalPeerID)
		{
			if (!IsNetGaining && World.LocalClock - NetTransformAuthorityChangedAt < LateMotionWindow)
			{
				Motion.GainMotion = (linear, angular);
				if (TryGetGainVelocity(out Vector3 late, out Vector3 lateAngular)) ApplyNetVelocity(late, lateAngular);
			}
			return;
		}
		Motion.GainMotion = (linear, angular);
		NetTransformAuthority = Root.Network.LocalPeerID;
	}

	internal override void OnNetTransformAuthorityChanged()
	{
		if (Root == null || Root.Network == null || NetTransformAuthority != Root.Network.LocalPeerID)
		{
			UpdateFreeze();
			return;
		}

		if (!Root.Network.IsServer && Root.IsLoaded && !IsNearLocalPlayer())
		{
			if (Motion.CanGain)
			{
				StartNetGain();
				UpdateFreeze();
				return;
			}
			if (Motion.Samples.Count > 0 && Root.NetTime - Motion.LastSampleTime < NetMotion.MaxGap)
			{
				Motion.WaitGain();
				StartInterpolating();
				UpdateFreeze();
				return;
			}
		}

		ApplyLatestNetSample();
		UpdateFreeze();

		if (TryGetGainVelocity(out Vector3 linear, out Vector3 angular))
		{
			ApplyNetVelocity(linear, angular);
		}
	}

	protected virtual void ApplyNetVelocity(Vector3 linear, Vector3 angular) { }

	internal bool IsNetBridging => netMotion != null && netMotion.IsBridging;

	internal bool IsNetResting => netMotion == null || netMotion.IsResting;

	internal bool IsNetAtRest => netMotion == null || netMotion.IsAtRest;

	internal void BeginNetBridge(Vector3 linear, Vector3 angular)
	{
		NetMotion net = Motion;
		net.IsBridging = true;
		net.Reset();
		Basis parent = GetNetParentBasis();
		UpdateFreeze();
		ApplyNetVelocity(parent * linear, parent.Orthonormalized() * angular);
	}

	internal void EndNetBridge(bool freeze)
	{
		Motion.IsBridging = false;
		if (freeze) UpdateFreeze();
	}

	internal (Transform3D Transform, Vector3 Velocity) GetNetBridgeState()
	{
		return (GetLocalTransform(), GetNetSendVelocity(false) ?? Vector3.Zero);
	}

	private bool IsNearLocalPlayer()
	{
		return Root.Players.LocalPlayer is Player local &&
			local.GetGlobalPosition().DistanceTo(GetGlobalPosition()) < Size.Length() / 2 + NetGainNearDistance;
	}

	private void StartNetGain()
	{
		Motion.StartGain();
		StartInterpolating();
	}

	internal override void FinishNetGain()
	{
		if (!IsNetGaining) return;

		bool moving = TryGetGainVelocity(out Vector3 linear, out Vector3 angular);
		netMotion!.FinishGain();
		UpdateFreeze();
		if (moving)
		{
			ApplyNetVelocity(linear, angular);
		}
	}

	private bool TryGetGainVelocity(out Vector3 linear, out Vector3 angular)
	{
		var motion = netMotion?.GainMotion;
		if (netMotion != null) netMotion.GainMotion = null;
		if (TryGetNetVelocity(out linear, out angular)) return true;
		if (motion == null) return false;

		Basis parent = GetNetParentBasis();
		linear = parent * motion.Value.Linear;
		angular = parent.Orthonormalized() * motion.Value.Angular;
		return true;
	}

	protected void SendRestNetTransform()
	{
		if (Root == null || Root.Network == null || !Root.IsLoaded || NetTransformAuthority != Root.Network.LocalPeerID) return;

		if (Root.Network.IsServer)
		{
			SendNetTransformReliable(true, true);
		}
		else
		{
			SendNetTransformUnreliable(true, true);
		}
	}

	/// <summary>
	/// Add collision shape, this is used for mirroring collision shapes to other body types
	/// </summary>
	/// <param name="collisionShape"></param>
	internal void AddCollisionShape(CollisionShape3D collisionShape)
	{
		if (CollisionShapes.Contains(collisionShape)) return;
		CollisionShapes.Add(collisionShape);
		AttachCollisionShape(collisionShape);
		EnsureRemoteTransform(collisionShape);
		CollisionShapeAdded?.Invoke(collisionShape);

		CreateAreaShape(collisionShape);
	}

	/// <summary>
	/// This function must be called if collision shape has been updated
	/// </summary>
	/// <param name="collisionShape">Target collision shape</param>
	internal void PostCollisionShapeUpdate(CollisionShape3D collisionShape)
	{
		RemoveCollisionShape(collisionShape, false, false);
		AddCollisionShape(collisionShape);
	}

	/// <summary>
	/// Remove collision shape from the mirror
	/// </summary>
	/// <param name="collisionShape">Target collision shape</param>
	/// <param name="free">Free the shape now?</param>
	internal void RemoveCollisionShape(CollisionShape3D collisionShape, bool free = true, bool revert = true)
	{
		if (!CollisionShapes.Contains(collisionShape)) return;
		CollisionShapes.Remove(collisionShape);
		_pendingAreaShapes.Remove(collisionShape);

		if (free)
			_remoteLinkConfigs.Remove(collisionShape);

		CleanupTrackedNodes(collisionShape, static state => state.TouchAreaNodes, true);
		CleanupTrackedNodes(collisionShape, static state => state.CollisionSyncNodes, false);

		if (revert && !free)
		{
			RevertCollisionShape(collisionShape);
		}
		else
		{
			CollisionRootShapes.Remove(collisionShape);
		}

		CollisionShapeRemoved?.Invoke(collisionShape);

		if (free && Node.IsInstanceValid(collisionShape))
		{
			collisionShape.QueueFree();
		}
	}

	private void CleanupTrackedNodes(CollisionShape3D collisionShape, Func<TrackedNodesState, List<Node>> selector, bool removeAreaShapes)
	{
		if (!_trackedNodes.TryGetValue(collisionShape, out TrackedNodesState? state)) return;

		List<Node> createdNodes = selector(state);
		foreach (Node node in createdNodes)
		{
			if (node != null && Node.IsInstanceValid(node))
			{
				if (removeAreaShapes && node is CollisionShape3D shape)
				{
					AreaCollisionShapes.Remove(shape);
				}

				if (node is RemoteTransform3D rt)
				{
					rt.RemotePath = new();
				}

				node.QueueFree();
			}
		}

		createdNodes.Clear();

		if (removeAreaShapes)
		{
			state.DirectAreaShape = null;
		}

		if (state.TouchAreaNodes.Count == 0 && state.CollisionSyncNodes.Count == 0)
		{
			_trackedNodes.Remove(collisionShape);
		}
	}

	internal void ClearCollisionShapes()
	{
		foreach (CollisionShape3D collision in CollisionShapes.ToArray())
		{
			RemoveCollisionShape(collision);
		}
	}


	private void CreateAreaShape(CollisionShape3D origin)
	{
		if (!Node.IsInstanceValid(origin)) return;

		// If is hidden, don't create area shape yet
		if (IsHidden && PhysicalRoot == null)
		{
			_pendingAreaShapes.Add(origin);
			return;
		}

		CreateAreaShapeInternal(origin);
	}

	internal static void SetRemoteLinkTarget(CollisionShape3D collisionShape, Node? target)
	{
		RemoteLinkConfig config = _remoteLinkConfigs.GetOrCreateValue(collisionShape);
		config.Target = target != null && Node.IsInstanceValid(target) ? target : null;
	}

	internal static void SetRemoteLinkOffset(CollisionShape3D collisionShape, Vector3 offset)
	{
		RemoteLinkConfig config = _remoteLinkConfigs.GetOrCreateValue(collisionShape);
		config.Offset = offset;
		config.HasOffset = true;
	}

	internal static void SetRemoteLinkScale(CollisionShape3D collisionShape, Vector3 scale)
	{
		RemoteLinkConfig config = _remoteLinkConfigs.GetOrCreateValue(collisionShape);
		config.Scale = scale;

		if (!_trackedNodes.TryGetValue(collisionShape, out TrackedNodesState? state)) return;

		foreach (Node node in state.CollisionSyncNodes)
		{
			if (node is RemoteTransform3D rt && Node.IsInstanceValid(rt))
			{
				rt.Scale = scale;
			}
		}

		foreach (Node node in state.TouchAreaNodes)
		{
			if (node is RemoteTransform3D rt && Node.IsInstanceValid(rt))
			{
				rt.Scale = scale * 1.01f;
			}
		}

		if (state.DirectAreaShape != null && Node.IsInstanceValid(state.DirectAreaShape))
		{
			state.DirectAreaShape.Scale = scale;
		}
	}

	private static RemoteLinkConfig? GetRemoteLinkConfig(CollisionShape3D collisionShape)
	{
		if (_remoteLinkConfigs.TryGetValue(collisionShape, out RemoteLinkConfig? config))
		{
			return config;
		}

		return null;
	}

	private static TrackedNodesState GetTrackedNodesState(CollisionShape3D collisionShape)
	{
		return _trackedNodes.GetOrCreateValue(collisionShape);
	}

	private static bool HasValidTrackedNodes(CollisionShape3D collisionShape, Func<TrackedNodesState, List<Node>> selector)
	{
		if (!_trackedNodes.TryGetValue(collisionShape, out TrackedNodesState? state))
		{
			return false;
		}

		List<Node> trackedNodes = selector(state);
		for (int i = trackedNodes.Count - 1; i >= 0; i--)
		{
			Node node = trackedNodes[i];
			if (node != null && Node.IsInstanceValid(node))
			{
				return true;
			}

			trackedNodes.RemoveAt(i);
		}

		if (state.TouchAreaNodes.Count == 0 && state.CollisionSyncNodes.Count == 0)
		{
			_trackedNodes.Remove(collisionShape);
		}

		return false;
	}

	private static void SetTrackedNodes(CollisionShape3D collisionShape, Func<TrackedNodesState, List<Node>> selector, IEnumerable<Node> nodes)
	{
		TrackedNodesState state = GetTrackedNodesState(collisionShape);
		List<Node> trackedNodes = selector(state);
		trackedNodes.RemoveAll(node => !Node.IsInstanceValid(node));
		trackedNodes.AddRange(nodes);
	}

	private void AttachRemoteLinkNode(CollisionShape3D origin, Node3D scaleNode)
	{
		RemoteLinkConfig? config = GetRemoteLinkConfig(origin);
		Node? target = config?.Target;

		if (target != null && Node.IsInstanceValid(target))
		{
			target.AddChild(scaleNode, @internal: Node.InternalMode.Back);
		}
		else
		{
			GDNode.AddChild(scaleNode, @internal: Node.InternalMode.Back);
		}

		scaleNode.Position = config is { HasOffset: true } ? config.Offset : Vector3.Zero;

		if (config != null)
		{
			scaleNode.Scale *= config.Scale;
		}
	}

	private RemoteTransform3D CreateRemoteLinkNode(CollisionShape3D origin, Node target)
	{
		RemoteTransform3D rt = new()
		{
			UseGlobalCoordinates = true
		};

		AttachRemoteLinkNode(origin, rt);

		rt.RemotePath = rt.GetPathTo(target);
		return rt;
	}

	private void EnsureRemoteTransform(CollisionShape3D origin)
	{
		if (!Node.IsInstanceValid(origin)) return;

		if (this is Part && origin.GetParent() == GDNode && GetRemoteLinkConfig(origin) is RemoteLinkConfig config && config.Target is Node3D target)
		{
			origin.Transform = target == GDNode ? new(Basis.FromScale(config.Scale), Vector3.Zero) : target.Transform;
			return;
		}

		if (HasValidTrackedNodes(origin, static state => state.CollisionSyncNodes))
		{
			return;
		}

		RemoteTransform3D remoteTransform = CreateRemoteLinkNode(origin, origin);
		SetTrackedNodes(origin, static state => state.CollisionSyncNodes, [remoteTransform]);
	}

	private static bool HasAreaShape(CollisionShape3D origin, Area3D area)
	{
		return _trackedNodes.TryGetValue(origin, out TrackedNodesState? state) &&
			state.TouchAreaNodes.Exists(node => Node.IsInstanceValid(node) && node.GetParent() == area);
	}

	private void CreateAreaShapeInternal(CollisionShape3D origin)
	{
		if (!Node.IsInstanceValid(origin) || origin.Shape == null) return;

		Shape3D sharedShape = origin.Shape;
		List<Node> createdNodes = [];

		CollisionShape3D CreateLinkedShape(Node parent)
		{
			CollisionShape3D newShape = new()
			{
				Shape = sharedShape,
				Disabled = IsHidden,
			};

			createdNodes.Add(newShape);

			// The area of a part moves along with it, so the shape in it only needs the size
			if (this is Part && parent == PhysicalArea && GetRemoteLinkConfig(origin) is { HasOffset: false } config && config.Target == GDNode)
			{
				newShape.Scale = config.Scale;
				parent.AddChild(newShape);
				GetTrackedNodesState(origin).DirectAreaShape = newShape;
				return newShape;
			}

			parent.AddChild(newShape);

			RemoteTransform3D rt = new()
			{
				UseGlobalCoordinates = true,
				Scale = new(1.01f, 1.01f, 1.01f)
			};
			createdNodes.Add(rt);

			AttachRemoteLinkNode(origin, rt);

			rt.RemotePath = rt.GetPathTo(newShape);
			return newShape;
		}

		// Handle Physical Area
		if (PhysicalArea != null)
		{
			var areaShape = CreateLinkedShape(PhysicalArea);
			AreaCollisionShapes.Add(areaShape);
		}

		// Handle Physical Root
		if (PhysicalRoot != null)
		{
			PhysicalRoot.EnsureTouchArea();

			if (PhysicalRoot.PhysicalArea != null && !HasAreaShape(origin, PhysicalRoot.PhysicalArea))
			{
				var areaShape2 = CreateLinkedShape(PhysicalRoot.PhysicalArea);
				AreaCollisionShapes.Add(areaShape2);
			}
		}

		if (createdNodes.Count == 0) return;

		SetTrackedNodes(origin, static state => state.TouchAreaNodes, createdNodes);
	}

	public static Physical? GetPhysicalFromCollider(Node collider)
	{
		if (_proxyToPhysical.TryGetValue(collider, out Physical? val)) return val;
		return null;
	}

	public static Physical? GetPhysicalFromBodyShape(CollisionObject3D body)
	{
		if (_bodyToPhysical.TryGetValue(body, out Physical? val))
			return val;

		return null;
	}

	private Node GetCollisionShapeRoot()
	{
		if (PhysicalRoot != null)
		{
			return PhysicalRoot.GDNode;
		}

		return GDNode;
	}

	private void AttachCollisionShape(CollisionShape3D origin)
	{
		if (!Node.IsInstanceValid(origin)) return;

		Node targetRoot = GetCollisionShapeRoot();
		if (!Node.IsInstanceValid(targetRoot)) return;

		if (origin.GetParent() == targetRoot)
		{
			if (!CollisionRootShapes.Contains(origin))
			{
				CollisionRootShapes.Add(origin);
			}
			return;
		}

		Transform3D global = origin.GlobalTransform;

		origin.Reparent(targetRoot);
		origin.GlobalTransform = global;

		CollisionRootShapes.Remove(origin);
		CollisionRootShapes.Add(origin);
	}

	private void RevertCollisionShape(CollisionShape3D origin)
	{
		if (!Node.IsInstanceValid(origin)) return;

		if (origin.GetParent() == GDNode)
		{
			CollisionRootShapes.Remove(origin);
			return;
		}

		Transform3D global = origin.GlobalTransform;

		origin.Reparent(GDNode);
		origin.GlobalTransform = global;

		CollisionRootShapes.Remove(origin);
	}

	internal void ApplyForceFromPlayer(Vector3 force)
	{
		if (Anchored) return;
		if (this is not Entity) return;
		((RigidBody3D)GDNode).ApplyCentralImpulse(force);
	}

	private void AreaEntered(Area3D area)
	{
		Physical? p = GetPhysicalFromCollider(area);
		if (p != null)
		{
			InternalInvokeTouched(p);
		}
	}

	private void AreaExited(Area3D area)
	{
		Physical? p = GetPhysicalFromCollider(area);
		if (p != null)
		{
			InternalInvokeTouchEnded(p);
		}
	}

	private void BodyShapeEntered(Rid bodyRid, Node3D body, long bodyShapeIndex, long localShapeIndex)
	{
		if (body is not CollisionObject3D collisionBody)
			return;

		Physical? p = GetPhysicalFromBodyShape(collisionBody);
		if (p != null)
		{
			InternalInvokeTouched(p);
		}
	}

	private void BodyShapeExited(Rid bodyRid, Node3D body, long bodyShapeIndex, long localShapeIndex)
	{
		if (body is not CollisionObject3D collisionBody)
			return;

		Physical? p = GetPhysicalFromBodyShape(collisionBody);
		if (p != null)
		{
			InternalInvokeTouchEnded(p);
		}
	}

	internal Rid GetRid()
	{
		if (PhysicalArea != null)
		{
			return PhysicalArea.GetRid();
		}

		return GetCollisionObject()?.GetRid() ?? default;
	}

	/// <summary>
	/// Add everything a physics query can hit of this object to <paramref name="rids"/>
	/// </summary>
	internal void AddRids(Godot.Collections.Array<Rid> rids)
	{
		if (IsDeleted) return;
		if (PhysicalArea != null)
		{
			rids.Add(PhysicalArea.GetRid());
		}

		if (GetCollisionObject() is CollisionObject3D body)
		{
			rids.Add(body.GetRid());
		}
	}

	internal Rid[] GetRids()
	{
		Godot.Collections.Array<Rid> rids = [];
		AddRids(rids);
		return [.. rids];
	}

	internal void InvokeTouched(Physical hit)
	{
		//if (!IsInstanceValid(this) || !IsInsideTree()) return;
		InternalInvokeTouched(hit);
		Rpc(nameof(NetInvokeTouched), hit.NetworkedObjectID);
	}

	internal void InvokeTouchEnded(Physical hit)
	{
		InternalInvokeTouchEnded(hit);
		Rpc(nameof(NetInvokeTouchEnded), hit.NetworkedObjectID);
	}

	internal void InvokeClicked(Player by)
	{
		InternalInvokeClicked(by);
		RpcId(1, nameof(NetInvokeClicked), by.NetworkedObjectID);
	}

	[NetRpc(AuthorityMode.Any, TransferMode = TransferMode.Reliable, AllowToServerOnly = false)]
	private void NetInvokeTouched(string touchedBy)
	{
		// Only allow player hit invoke
		if (GetSendingPlayer(touchedBy) is Player plr && !plr.IsDead)
		{
			// Ignore invalid touches (touches that are out of range)
			if (!IsTouchedValid(plr)) return;

			InternalInvokeTouched(plr);
		}
	}

	[NetRpc(AuthorityMode.Any, TransferMode = TransferMode.Reliable, AllowToServerOnly = false)]
	private void NetInvokeTouchEnded(string touchedBy)
	{
		// Only allow player hit invoke
		if (GetSendingPlayer(touchedBy) is Player plr)
		{
			InternalInvokeTouchEnded(plr, true);
		}
	}

	private Player? GetSendingPlayer(string playerID)
	{
		// Players only report their own touches and clicks
		return Root.GetNetObjectFromID(playerID) is Player plr && plr.PeerID == RemoteSenderId ? plr : null;
	}

	private bool IsTouchedValid(Player plr)
	{
		// Check if player position is in vaild range
		return GetSelfBound().Grow(TouchedGapCheck).HasPoint(plr.GetGlobalPosition());
	}

	[NetRpc(AuthorityMode.Any, TransferMode = TransferMode.Reliable)]
	private void NetInvokeClicked(string touchedBy)
	{
		// Only allow player hit invoke
		if (GetSendingPlayer(touchedBy) is Player plr)
		{
			InternalInvokeClicked(plr);
		}
	}

	private void InternalInvokeTouched(Physical physical)
	{
		if (physical == this) return;
		// Ignore dead NPCs, their position could be inaccurate
		if (physical is NPC npc && npc.IsDead) return;

		// Ignore player that's not ready
		if (physical is Player plr && !plr.IsReady) return;

		if (_touchContacts.TryGetValue(physical, out int count))
		{
			_touchContacts[physical] = count + 1;
			_touchEnding.Remove(physical);
			return;
		}

		foreach (Physical stale in _touchContacts.Keys.Where(p => p.IsDeleted).ToArray())
		{
			_touchContacts.Remove(stale);
		}

		_touchContacts[physical] = 1;
		Touched.Invoke(physical);
	}

	private void InternalInvokeTouchEnded(Physical physical, bool immediate = false)
	{
		// Ignore player that's not ready
		if (physical is Player plr && !plr.IsReady) return;

		if (!_touchContacts.TryGetValue(physical, out int count) || count == 0)
			return;

		if (count > 1)
		{
			_touchContacts[physical] = count - 1;
			return;
		}

		if (immediate || !GDNode.IsInsideTree())
		{
			_touchEnding.Remove(physical);
			_touchContacts.Remove(physical);
			TouchEnded.Invoke(physical);
			return;
		}

		_touchContacts[physical] = 0;
		_touchEndCount++;
		ulong ending = _touchEndCount;
		_touchEnding[physical] = ending;
		GDNode.GetTree().CreateTimer(TouchEndDelay).Timeout += () => FinishTouchEnded(physical, ending);
	}

	private void FinishTouchEnded(Physical physical, ulong ending)
	{
		if (!_touchEnding.TryGetValue(physical, out ulong current) || current != ending)
			return;

		_touchEnding.Remove(physical);
		_touchContacts.Remove(physical);
		TouchEnded.Invoke(physical);
	}

	private void InternalInvokeClicked(Player by)
	{
		Clicked.Invoke(by);
	}

	protected void EnsureTouchArea()
	{
		if (PhysicalArea != null) return;
		if (!Node.IsInstanceValid(GDNode3D)) return;

		PhysicalArea = new()
		{
			Monitorable = true,
			Monitoring = _canTouch,
			Scale = new(1.01f, 1.01f, 1.01f)
		};

		SetCollisionMask(2, true);

		PhysicalArea.AreaEntered += AreaEntered;
		PhysicalArea.AreaExited += AreaExited;

		PhysicalArea.BodyShapeEntered += BodyShapeEntered;
		PhysicalArea.BodyShapeExited += BodyShapeExited;

		_proxyToPhysical[PhysicalArea] = this;
		GDNode3D.AddChild(PhysicalArea, false, Node.InternalMode.Front);

		foreach (CollisionShape3D item in CollisionShapes)
		{
			CreateAreaShape(item);
		}
	}

	[ScriptMethod]
	public void SetCollisionLayer(int layer, bool value)
	{
		CollisionLayers = BitmapUtils.Set(CollisionLayers, layer, value);
	}

	[ScriptMethod]
	public void SetCollisionMask(int layer, bool value)
	{
		CollisionMask = BitmapUtils.Set(CollisionMask, layer, value);
	}

	[ScriptMethod]
	public bool GetCollisionLayer(int layer)
	{
		return BitmapUtils.Get(CollisionLayers, layer);
	}

	[ScriptMethod]
	public bool GetCollisionMask(int layer)
	{
		return BitmapUtils.Get(CollisionMask, layer);
	}

	[ScriptMethod]
	public Physical[] GetTouching()
	{
		EnableCanTouch();

		if (_touchContacts.Count == 0)
			return [];

		List<Physical> phys = [];

		foreach (var (physical, count) in _touchContacts)
		{
			if (count == 0 || physical == null || physical.IsDeleted)
				continue;

			phys.Add(physical);
		}

		return [.. phys];
	}

	[ScriptMethod]
	public void MovePosition(Vector3 position)
	{
		Position += position;
	}

	[ScriptMethod]
	public void MoveRotation(Vector3 rotation)
	{
		Rotation += rotation;
	}

	[ScriptMethod]
	public void AddForce(Vector3 force, ForceModeEnum mode = ForceModeEnum.Force)
	{
		PrepareForce();
		ApplyAddForce(force, mode);
	}

	internal virtual void ApplyAddForce(Vector3 force, ForceModeEnum mode) { throw new NotImplementedException(ClassName + " does not support this force function"); }

	[ScriptMethod]
	public void AddTorque(Vector3 force, ForceModeEnum mode = ForceModeEnum.Force)
	{
		PrepareForce();
		ApplyAddTorque(force, mode);
	}

	internal virtual void ApplyAddTorque(Vector3 force, ForceModeEnum mode) { throw new NotImplementedException(ClassName + " does not support this force function"); }

	[ScriptMethod]
	public void AddForceAtPosition(Vector3 force, Vector3 position, ForceModeEnum mode = ForceModeEnum.Force)
	{
		PrepareForce();
		ApplyAddForceAtPosition(force, position, mode);
	}

	internal virtual void ApplyAddForceAtPosition(Vector3 force, Vector3 position, ForceModeEnum mode) { throw new NotImplementedException(ClassName + " does not support this force function"); }

	[ScriptMethod]
	public void AddRelativeForce(Vector3 force, ForceModeEnum mode = ForceModeEnum.Force)
	{
		PrepareForce();
		ApplyAddRelativeForce(force, mode);
	}

	internal virtual void ApplyAddRelativeForce(Vector3 force, ForceModeEnum mode) { throw new NotImplementedException(ClassName + " does not support this force function"); }

	[ScriptMethod]
	public void AddRelativeTorque(Vector3 torque, ForceModeEnum mode = ForceModeEnum.Force)
	{
		PrepareForce();
		ApplyAddRelativeTorque(torque, mode);
	}

	internal virtual void ApplyAddRelativeTorque(Vector3 torque, ForceModeEnum mode) { throw new NotImplementedException(ClassName + " does not support this force function"); }

	protected void PrepareForce()
	{
		FinishNetGain();
		if (this is not RigidBody || Root == null || Root.Network == null || !Root.Network.IsServer || !ExistInNetwork || IsApplyingNetProp) return;
		LastServerPush = World.LocalClock;
		if (NetTransformAuthority != 1 && NetworkOwnershipAuto)
		{
			AssignNetworkOwner(1);
		}
	}

	[ScriptEnum("ForceMode")]
	public enum ForceModeEnum
	{
		Force,
		Acceleration,
		Impulse,
		VelocityChange
	}
}
