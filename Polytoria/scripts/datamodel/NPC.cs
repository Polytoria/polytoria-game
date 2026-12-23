// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Godot.Collections;
using Polytoria.Attributes;
using Polytoria.Client;
using Polytoria.Networking;
using Polytoria.Scripting;
using Polytoria.Shared;
using Polytoria.Utils;
using Polytoria.Providers.PlayerMovement;

namespace Polytoria.Datamodel;

[Instantiable]
public partial class NPC : Physical
{
	private const float CoyoteTime = 0.15f;
	private const float NavigationDistance = 2.25f;
	private const float NavOffsetMaxDistance = 1f;
	private const int NavOffsetMaxTicks = 8;
	public const float BodyRotateLerp = 10f;
	private const float StepHeight = 1.5f;
	private const int RestDelayTicks = 10;
	private const float RestTravelLimit = 0.005f;
	private const float FloorAngleTolerance = 0.01f;
	private Tool? _holdingTool;
	private Seat? _sittingIn;
	private CharacterModel? _sitPoseModel;
	private Node? _seatCollisionNode;
	private CharacterModel? _character;
	private Dynamic? _moveTarget;

	public CharacterBody3D CharBody3D = null!;
	public const float ForwardRaycastRange = 1;
	public const float StairForwardRaycastRange = 4;
	public const float NameTagHeightMinus = 3f;
	private Vector3 _vertical = Vector3.Up;
	private Vector3 _seatOffset = new(0, 1.7f, 0);
	private float _health = 100;
	private RemoteTransform3D? _toolRemoteTransform;
	private float _maxHealth = 100;
	private float _jumpPower = 36;
	private float _walkSpeed = 16;
	private PlayerMovementModeEnum _movementMode = PlayerMovementModeEnum.Default;
	private string _displayName = "";
	private Sound? _jumpSound;
	private bool _lastOnFloorState = false;
	private float _timeSinceGrounded = 0f;
	private bool _coyoteUsed = false;
	private Node3D? _navAgentContainer;
	private NavigationAgent3D? _navAgent;
	private Vector3 _navOffset;
	private Vector3 _navOffsetOrigin;
	private int _navOffsetTicks;
	private uint _navOffsetMapIteration;

	private int _restTicks;
	private Transform3D _restTransform;
	private KinematicCollision3D? _restContact;

	private Vector3 _nametagOffset = Vector3.Zero;
	private Vector3 _fixedNametagOffset = new(0, 3, 0);
	private float _nametagVisibleRadius = 40;
	private bool _useNametag = true;
	protected Nametag? Nametag;

	// Pending properties to apply to character
	private Color? _pendingHeadColor;
	private Color? _pendingTorsoColor;
	private Color? _pendingLeftArmColor;
	private Color? _pendingRightArmColor;
	private Color? _pendingLeftLegColor;
	private Color? _pendingRightLegColor;
	private int? _pendingFaceID;

	protected override float PositionSyncThreshold => 0.1f;
	protected override float RotationSyncThreshold => 1f;

	[Editable, ScriptProperty, SyncVar(Unreliable = true, AllowAuthorWrite = true)]
	public override Vector3 Velocity
	{
		get
		{
			return CharacterVelocity;
		}
		set
		{
			if (this is Player plr)
			{
				plr.LastVelocity = value;
				plr.ExternalVelocity = value;
			}

			CharacterVelocity = value;

			OnPropertyChanged();
		}
	}

	internal void ApplyInternalVelocity(Vector3 velocity)
	{
		UpdateVelocityInternal(velocity);
		CharacterVelocity = velocity;
		OnPropertyChanged(nameof(Velocity));
	}


	[Editable, ScriptProperty, NoSync, Attributes.Obsolete("Apply them to Character"), CloneIgnore]
	public Color HeadColor
	{
		get => (Character is PolytorianModel polytorian) ? polytorian.HeadColor : _pendingHeadColor ?? new Color();
		set
		{
			if (Character is PolytorianModel polytorian)
			{
				polytorian.HeadColor = value;
				_pendingHeadColor = null;
			}
			else
			{
				_pendingHeadColor = value;
			}
		}
	}

	[Editable, ScriptProperty, NoSync, Attributes.Obsolete("Apply them to Character instead"), CloneIgnore]
	public Color TorsoColor
	{
		get => (Character is PolytorianModel polytorian) ? polytorian.TorsoColor : _pendingTorsoColor ?? new Color();
		set
		{
			if (Character is PolytorianModel polytorian)
			{
				polytorian.TorsoColor = value;
				_pendingTorsoColor = null;
			}
			else
			{
				_pendingTorsoColor = value;
			}
		}
	}

	[Editable, ScriptProperty, NoSync, Attributes.Obsolete("Apply them to Character instead"), CloneIgnore]
	public Color LeftArmColor
	{
		get => (Character is PolytorianModel polytorian) ? polytorian.LeftArmColor : _pendingLeftArmColor ?? new Color();
		set
		{
			if (Character is PolytorianModel polytorian)
			{
				polytorian.LeftArmColor = value;
				_pendingLeftArmColor = null;
			}
			else
			{
				_pendingLeftArmColor = value;
			}
		}
	}

	[Editable, ScriptProperty, NoSync, Attributes.Obsolete("Apply them to Character instead"), CloneIgnore]
	public Color RightArmColor
	{
		get => (Character is PolytorianModel polytorian) ? polytorian.RightArmColor : _pendingRightArmColor ?? new Color();
		set
		{
			if (Character is PolytorianModel polytorian)
			{
				polytorian.RightArmColor = value;
				_pendingRightArmColor = null;
			}
			else
			{
				_pendingRightArmColor = value;
			}
		}
	}

	[Editable, ScriptProperty, NoSync, Attributes.Obsolete("Apply them to Character instead"), CloneIgnore]
	public Color LeftLegColor
	{
		get => (Character is PolytorianModel polytorian) ? polytorian.LeftLegColor : _pendingLeftLegColor ?? new Color();
		set
		{
			if (Character is PolytorianModel polytorian)
			{
				polytorian.LeftLegColor = value;
				_pendingLeftLegColor = null;
			}
			else
			{
				_pendingLeftLegColor = value;
			}
		}
	}

	[Editable, ScriptProperty, NoSync, Attributes.Obsolete("Apply them to Character instead"), CloneIgnore]
	public Color RightLegColor
	{
		get => (Character is PolytorianModel polytorian) ? polytorian.RightLegColor : _pendingRightLegColor ?? new Color();
		set
		{
			if (Character is PolytorianModel polytorian)
			{
				polytorian.RightLegColor = value;
				_pendingRightLegColor = null;
			}
			else
			{
				_pendingRightLegColor = value;
			}
		}
	}

	[Editable, ScriptProperty, NoSync, Attributes.Obsolete("Apply them to Character instead"), CloneIgnore]
	public int FaceID
	{
		get => (Character is PolytorianModel polytorian) ? polytorian.FaceID : _pendingFaceID ?? 0;
		set
		{
			if (Character is PolytorianModel polytorian)
			{
				polytorian.FaceID = value;
				_pendingFaceID = null;
			}
			else
			{
				_pendingFaceID = value;
			}
		}
	}

	[Editable, ScriptProperty]
	public Vector3 SeatOffset
	{
		get => _seatOffset;
		set
		{
			_seatOffset = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public float Health
	{
		get => _health;
		set
		{
			if (this is Player plr && !plr.IsReady) return;
			float oldHealth = _health;
			_health = value;
			if (_health <= 0 && !IsDead)
			{
				TriggerNPCDead();
			}
			Nametag?.UpdateNameTag();
			OnPropertyChanged();
			if (_health != oldHealth)
			{
				HealthChanged.Invoke(_health, oldHealth);
			}
		}
	}

	[Editable, ScriptProperty]
	public float MaxHealth
	{
		get => _maxHealth;
		set
		{
			_maxHealth = value;
			Nametag?.UpdateNameTag();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public float JumpPower
	{
		get => _jumpPower;
		set
		{
			_jumpPower = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public float WalkSpeed
	{
		get => _walkSpeed;
		set
		{
			_walkSpeed = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public float MaxSlopeAngle
	{
		get => Mathf.RadToDeg(CharBody3D.FloorMaxAngle);
		set
		{
			CharBody3D.FloorMaxAngle = Mathf.DegToRad(value);
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public PlayerMovementModeEnum MovementMode
	{
		get => _movementMode;
		set
		{
			_movementMode = value;

			if (this is Player plr)
			{
				plr.PlayerMovement = _movementMode switch
				{
					PlayerMovementModeEnum.Default => new DefaultMovement() { Root = Root, Target = plr },
					_ => null,
				};
			}

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public bool UseNametag
	{
		get => _useNametag;
		set
		{
			_useNametag = value;
			Nametag?.UpdateNameTag();
			OnPropertyChanged();
		}
	}


	[Editable, ScriptProperty]
	public Vector3 NametagOffset
	{
		get => _nametagOffset;
		set
		{
			_nametagOffset = value;
			RecalculateNametagOffset();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public float NametagVisibleRadius
	{
		get => _nametagVisibleRadius;
		set
		{
			_nametagVisibleRadius = value;
			Nametag?.UpdateNameTag();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public string DisplayName
	{
		get => _displayName;
		set
		{
			_displayName = value;
			Nametag?.UpdateNameTag();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public Sound? JumpSound
	{
		get => _jumpSound;
		set
		{
			_jumpSound = value;
			OnPropertyChanged();
		}
	}

	[SyncVar, ScriptProperty]
	public bool IsSitting { get; internal set; } = false;

	[SyncVar, ScriptProperty]
	public bool IsDead { get; internal set; } = false;

	[SyncVar, ScriptProperty]
	public Tool? HoldingTool
	{
		get
		{
			if (_holdingTool != null && _holdingTool.IsDeleted)
			{
				_holdingTool = null;
			}
			return _holdingTool;
		}
		internal set => _holdingTool = value;
	}

	[SyncVar, ScriptProperty]
	public Seat? SittingIn
	{
		get
		{
			if (_sittingIn != null && _sittingIn.IsDeleted)
			{
				_sittingIn = null;
			}
			return _sittingIn;
		}
		internal set => _sittingIn = value;
	}

	[Editable, ScriptProperty, SyncVar]
	public CharacterModel? Character
	{
		get
		{
			if (_character != null && _character.IsDeleted)
			{
				_character = null;
			}
			return _character;
		}
		internal set => _character = value;
	}

	[Editable, ScriptProperty, SyncVar]
	public Vector3 Vertical
	{
		get => _vertical;
		set
		{
			_vertical = value;
			CharBody3D.UpDirection = value;
			OnPropertyChanged();
		}
	}

	[SyncVar, ScriptProperty]
	public Dynamic? MoveTarget
	{
		get
		{
			if (_moveTarget != null && _moveTarget.IsDeleted)
			{
				_moveTarget = null;
			}
			return _moveTarget;
		}
		set
		{
			_moveTarget = value;
			OnPropertyChanged();
		}
	}

	[ScriptProperty, ScriptLegacyProperty("Grounded")]
	public bool IsOnGround => CharBody3D.IsOnFloor();

	[ScriptProperty]
	public bool IsOnCeiling => CharBody3D.IsOnCeiling();

	[ScriptProperty] public float NavDestinationDistance => _navAgent == null ? Mathf.Inf : _navAgent.DistanceToTarget();

	[ScriptProperty]
	public bool NavDestinationReached { get; private set; } = false;

	[ScriptProperty] public bool NavDestinationValid => _navAgent != null && _navAgent.IsTargetReachable();

	public Vector3 CharacterVelocity = Vector3.Zero;

	[ScriptProperty]
	public PTSignal Died { get; private set; } = new();

	[ScriptProperty]
	public PTSignal<float, float> HealthChanged { get; private set; } = new();

	[ScriptProperty]
	public PTSignal Jumped { get; private set; } = new();

	[ScriptProperty]
	public PTSignal LeftGround { get; private set; } = new();

	[ScriptProperty]
	public PTSignal<Seat> Seated { get; private set; } = new();

	[ScriptProperty]
	public PTSignal<Seat> Unseated { get; private set; } = new();

	[ScriptProperty]
	public PTSignal Landed { get; private set; } = new();

	[ScriptProperty]
	public PTSignal NavFinished { get; private set; } = new();

	public override Node CreateGDNode()
	{
		return new CharacterBody3D() { FloorMaxAngle = Mathf.DegToRad(80f) };
	}

	public override void InitGDNode()
	{
		CharBody3D = (CharacterBody3D)GDNode;
		base.InitGDNode();
	}

	public override void Init()
	{
		base.Init();
		EnsureTouchArea();
		OverridePhysicsProcess = true;

		// Create nametag
		if (!Globals.IsHeadless)
		{
			Nametag = Globals.CreateInstanceFromScene<Nametag>("res://scenes/client/spatial/nametag.tscn");
			Nametag.Target = this;
			GDNode3D.AddChild(Nametag);
			excludedBoundNodes.Add(Nametag);
		}

		ChildAdded.Connect(OnChildAdded);
		ChildRemoved.Connect(OnChildRemoved);

		RecalculateNametagOffset();

		// Force these to always be on
		SetProcess(true);
		SetPhysicsProcess(true);
	}

	public override void InitOverrides()
	{
		Anchored = false;
	}

	public override void PreDelete()
	{
		ChildAdded.Disconnect(OnChildAdded);
		ChildRemoved.Disconnect(OnChildRemoved);
		_navAgent?.NavigationFinished -= OnNavFinished;
		base.PreDelete();
	}

	private void OnChildAdded(Instance n)
	{
		if (n is Tool t)
		{
			InternalAttachTool(t);
		}
	}

	private void OnChildRemoved(Instance n)
	{
		if (n is Tool)
		{
			if (n == _holdingTool)
			{
				HoldingTool = null;
			}
			InternalDetachTool();
		}
	}

	public override void Ready()
	{
		if (Root.IsLegacyWorld && Root.Network.IsServer && Character == null && !PendingProps.Contains(nameof(Character)))
		{
			// Create default character on legacy world. If character is not set (clients receive it from the server)
			Root.Insert.InitializeDefaultNPC(this);

			if (Character is PolytorianModel polytorian)
			{
				if (_pendingHeadColor.HasValue)
				{
					polytorian.HeadColor = _pendingHeadColor.Value;
					_pendingHeadColor = null;
				}
				if (_pendingTorsoColor.HasValue)
				{
					polytorian.TorsoColor = _pendingTorsoColor.Value;
					_pendingTorsoColor = null;
				}
				if (_pendingLeftArmColor.HasValue)
				{
					polytorian.LeftArmColor = _pendingLeftArmColor.Value;
					_pendingLeftArmColor = null;
				}
				if (_pendingRightArmColor.HasValue)
				{
					polytorian.RightArmColor = _pendingRightArmColor.Value;
					_pendingRightArmColor = null;
				}
				if (_pendingLeftLegColor.HasValue)
				{
					polytorian.LeftLegColor = _pendingLeftLegColor.Value;
					_pendingLeftLegColor = null;
				}
				if (_pendingRightLegColor.HasValue)
				{
					polytorian.RightLegColor = _pendingRightLegColor.Value;
					_pendingRightLegColor = null;
				}
				if (_pendingFaceID.HasValue)
				{
					polytorian.FaceID = _pendingFaceID.Value;
					_pendingFaceID = null;
				}
			}
		}

		if (IsSitting && SittingIn != null)
		{
			InternalSit(SittingIn);
		}

		if (HoldingTool != null)
		{
			InternalAttachTool(HoldingTool);
		}

		RecalculateNametagOffset();
		base.Ready();
	}

#if CREATOR
	public override void CreatorInserted()
	{
		Root.Insert.InitializeDefaultNPC(this);
		base.CreatorInserted();
	}
#endif

	private void RecalculateNametagOffset()
	{
		if (Nametag == null || !Nametag.IsInsideTree()) { return; }
		Nametag.Position = NametagOffset + _fixedNametagOffset;
	}

	private static Vector3 SetAxisOf(Vector3 v, Vector3 axis, float value)
	{
		return v.Slide(axis) + value * axis;
	}

	public override void PhysicsProcess(double delta)
	{
		base.PhysicsProcess(delta);

		if (Root == null || IsDeleted) return;
		if (Anchored || IsHidden) return;
		if (!Root.IsLoaded) return;

		// Only enable physics in client mode
		if (Root.SessionType != World.SessionTypeEnum.Client) return;

		// Kill player if fall off the map
		if (Position.Y < Root.Environment.PartDestroyHeight)
		{
			if (this is Player player)
			{
				if (Root.Network.IsServer || player.IsLocal) Kill();
			}
			else if ((Root.Network.IsServer || !ExistInNetwork) && IsNetworkReady)
			{
				Delete();
				return;
			}
		}

		if (IsSitting)
		{
			if (SittingIn == null) return;

			SetSeatCollisionException((SittingIn.PhysicalRoot ?? SittingIn).GDNode);

			if (Root.Network.IsServer)
			{
				SetGlobalPosition(SittingIn.Position + SeatOffset.Y * Up);
				if (SittingIn.SitDirectionLocked)
				{
					GDNode3D.GlobalBasis = new(SittingIn.Quaternion);
				}
				else
				{
					GDNode3D.GlobalBasis = new(new Quaternion(Up, SittingIn.Up) * Quaternion);
				}
				return;
			}

			if (!OverrideNetworkTransform)
			{
				InternalSit(SittingIn);
			}
			else
			{
				ApplySitPose();
			}

			Velocity = Vector3.Zero;
			FollowSeat();
			Character?.PlayIdle();
			return;
		}

		if (MovementMode == PlayerMovementModeEnum.Scripted) return;
		if (this is Player plr && !plr.IsLocal) return;

		if (Root.Network.LocalPeerID != NetworkAuthority && ExistInNetwork) return;

		if (CharBody3D != null)
		{
			bool isOnFloor = CharBody3D.IsOnFloor();

			if (isOnFloor)
			{
				_timeSinceGrounded = 0f;
			}
			else
			{
				_timeSinceGrounded += (float)delta;
			}

			bool isOnCeiling = CharBody3D.IsOnCeiling();
			bool playerNPCOverride = this is Player p && !p.CanMove;

			CharacterModel.CharacterModelStateEnum finalState = CharacterModel.CharacterModelStateEnum.Idle;
			Vector3? walkTarget = null;
			float animSpeed = 1;

			if (MoveTarget != null)
			{
				walkTarget = MoveTarget.GetGlobalPosition();
			}

			if (_navAgent != null)
			{
				UpdateNavAgentPosition(isOnFloor);
				walkTarget = _navAgent.GetNextPathPosition();
			}

			if (walkTarget.HasValue)
			{
				Vector3 dir = (walkTarget.Value - GetGlobalPosition()).Slide(Vertical).Normalized();
				CharacterVelocity = (dir * WalkSpeed).Slide(Vertical) + CharacterVelocity.Project(Vertical);
				// Apply rotation by move direction
				Vector3 a = new Quaternion(Up, Vertical) * Forward;
				float angle = Mathf.Asin(Mathf.Clamp(a.Cross(dir).Dot(Vertical), -1, 1));
				if (a.Dot(dir) < 0) angle = Mathf.Pi - angle;
				if (angle > Mathf.Pi) angle -= Mathf.Tau;
				Quaternion = new Quaternion(Vertical, angle * MathUtils.ExpDecay((float)delta, BodyRotateLerp)) * Quaternion;

				float distanceToTarget = GetGlobalPosition().DistanceTo(walkTarget.Value);

				if (distanceToTarget > 0.5f)
				{
					finalState = CharacterModel.CharacterModelStateEnum.Walking;
					animSpeed = WalkSpeed / 8;
					TryStepUp();
				}
			}
			else if (this is not Player || playerNPCOverride)
			{
				CharacterVelocity = CharacterVelocity.Project(Vertical);
			}

			if (!isOnFloor)
			{
				finalState = CharacterModel.CharacterModelStateEnum.Jumping;
			}

			if (this is not Player)
			{
				Character?.SetState(finalState);
				Character?.SetAnimSpeed(animSpeed);
			}

			// Apply gravity
			if (!isOnFloor)
			{
				CharacterVelocity += Vertical * (Root.Environment.Gravity.Dot(Vertical) * (float)delta);
			}
			else if (isOnFloor && CharacterVelocity.Dot(Vertical) < 0)
			{
				// Cancel downward velocity when on floor
				CharacterVelocity = CharacterVelocity.Slide(Vertical);
			}

			// Prevent sticking
			if (isOnCeiling && CharacterVelocity.Dot(Vertical) > 0)
			{
				CharacterVelocity = CharacterVelocity.Slide(Vertical);
			}

			UpdateVelocityInternal(CharacterVelocity);
			if (this is not Player)
			{
				bool isStanding = isOnFloor && !walkTarget.HasValue && CharacterVelocity == Vector3.Zero;
				if (!UpdateRest(isStanding))
				{
					CharBody3D.Velocity = Velocity;
					CharBody3D.MoveAndSlide();
				}
			}

			if (isOnFloor != _lastOnFloorState)
			{
				_lastOnFloorState = isOnFloor;

				// On floor change
				if (isOnFloor)
				{
					_coyoteUsed = false;
					Landed.Invoke();
				}
				else
				{
					LeftGround.Invoke();
				}
			}
		}
	}

	/// <summary>
	/// Keeps the nav agent on the navigation mesh in case of unstable vertical changes.
	/// Finding the closest point searches the whole mesh, so the offset to it is reused over a short distance.
	/// </summary>
	private void UpdateNavAgentPosition(bool isOnFloor)
	{
		Vector3 position = GetGlobalPosition();

		if (!isOnFloor)
		{
			_navOffsetTicks = 0;
			_navAgentContainer?.Position = position;
			return;
		}

		Rid map = Root.World3D.NavigationMap;
		uint mapIteration = NavigationServer3D.MapGetIterationId(map);
		if (_navOffsetTicks <= 0 || mapIteration != _navOffsetMapIteration || position.DistanceTo(_navOffsetOrigin) > NavOffsetMaxDistance)
		{
			_navOffset = NavigationServer3D.MapGetClosestPoint(map, position) - position;
			_navOffsetMapIteration = mapIteration;
			_navOffsetOrigin = position;
			_navOffsetTicks = NavOffsetMaxTicks;
		}

		_navOffsetTicks--;
		_navAgentContainer?.Position = position + _navOffset;
	}

	/// <summary>
	/// Tracks how long the NPC has been standing still.
	/// Returns true while it rests undisturbed on its floor, when MoveAndSlide would leave everything as it is.
	/// </summary>
	private bool UpdateRest(bool isStanding)
	{
		if (!isStanding)
		{
			_restTicks = 0;
			return false;
		}

		Transform3D current = GDNode3D.GlobalTransform;
		if (current != _restTransform)
		{
			_restTransform = current;
			_restTicks = 0;
			return false;
		}

		_restTicks++;
		if (_restTicks <= RestDelayTicks)
		{
			return false;
		}

		if (!IsFloorContactAtRest(current))
		{
			_restTicks = 0;
			return false;
		}

		return true;
	}

	/// <summary>
	/// Checks that a still floor supports the NPC and nothing pushes into it.
	/// This motion test costs a fraction of a slide, which also marks the whole node tree of the character as moved.
	/// </summary>
	private bool IsFloorContactAtRest(Transform3D current)
	{
		_restContact ??= new();
		return CharBody3D.TestMove(current, Vector3.Zero, _restContact, CharBody3D.SafeMargin, true)
			&& _restContact.GetTravel().Length() < RestTravelLimit
			&& _restContact.GetAngle(0, Vertical) <= CharBody3D.FloorMaxAngle + FloorAngleTolerance
			&& _restContact.GetColliderVelocity() == Vector3.Zero;
	}

	[ScriptMethod]
	public void Move(Vector3 velo)
	{
		CharacterVelocity = velo;
		UpdateVelocityInternal(CharacterVelocity);
		CharBody3D.Velocity = Velocity;
		CharBody3D.MoveAndSlide();
		CharacterVelocity = CharBody3D.Velocity;
		UpdateVelocityInternal(CharacterVelocity);
	}

	[ScriptMethod]
	public void Kill()
	{
		Health = 0;
		RpcId(1, nameof(NetKill));
	}

	[NetRpc(AuthorityMode.Authority, TransferMode = TransferMode.Reliable)]
	private void NetKill()
	{
		Health = 0;
	}

	private void TriggerNPCDead()
	{
		if (IsDead) return;
		if (Root.SessionType != World.SessionTypeEnum.Client) return;
		Anchored = true;
		OverrideCanCollide = true;
		OverrideCanCollideTo = false;
		if (Root.Network == null || Root.Network.IsServer || NetworkAuthority == Root.Network.LocalPeerID)
		{
			Unsit(false);
		}
		UpdateCollision();

		Character?.Animator?.StopAnimation();
		Character?.Animator?.StopOneShotAnimation();

		if (Character is PolytorianModel ptmodel)
		{
			ptmodel.StartRagdoll(Velocity);
		}
		IsDead = true;
		Died.Invoke();
	}

	private bool IsWallNormal(Vector3 normal)
	{
		return Mathf.Abs(normal.Dot(Vertical)) < 0.01f;
	}

	private bool HasWallContact(int slideCount)
	{
		for (int slideIdx = 0; slideIdx < slideCount; slideIdx++)
		{
			using KinematicCollision3D contact = CharBody3D.GetSlideCollision(slideIdx);
			int collisionCount = contact.GetCollisionCount();
			for (int collisionIdx = 0; collisionIdx < collisionCount; collisionIdx++)
			{
				if (IsWallNormal(contact.GetNormal(collisionIdx)))
				{
					return true;
				}
			}
		}

		return false;
	}

	[ScriptMethod]
	public bool TryStepUp()
	{
		if (CharBody3D == null)
		{
			return false;
		}

		if (!CharBody3D.IsOnFloor())
		{
			return false;
		}

		int slideCount = CharBody3D.GetSlideCollisionCount();

		if (slideCount <= 0)
		{
			return false;
		}

		Vector3 desiredVelocity = Velocity;
		Vector3 desiredXZ = desiredVelocity.Slide(Vertical);
		if (desiredXZ.LengthSquared() < 0.0001f)
		{
			return false;
		}

		if (!HasWallContact(slideCount))
		{
			return false;
		}

		float groundAltitude;
		{
			using KinematicCollision3D downHit = new();
			bool hasGround = CharBody3D.TestMove(CharBody3D.GlobalTransform, Vertical * -(StepHeight + 0.05f), downHit, 0.001f, true);
			if (!hasGround)
			{
				return false;
			}

			groundAltitude = downHit.GetPosition().Dot(Vertical);
		}

		const float stepSearchOvershoot = 0.05f;

		PhysicsDirectSpaceState3D spaceState = Root.World3D.DirectSpaceState;
		using PhysicsRayQueryParameters3D parameters = new()
		{
			Exclude = [CharBody3D.GetRid()],
			CollideWithAreas = false,
			CollideWithBodies = true,
		};

		for (int slideIdx = 0; slideIdx < slideCount; slideIdx++)
		{
			using KinematicCollision3D stepTest = CharBody3D.GetSlideCollision(slideIdx);
			int collisionCount = stepTest.GetCollisionCount();
			for (int collisionIdx = 0; collisionIdx < collisionCount; collisionIdx++)
			{
				Vector3 n = stepTest.GetNormal(collisionIdx);
				if (!IsWallNormal(n))
				{
					continue;
				}

				Vector3 p = stepTest.GetPosition(collisionIdx);
				if (p.Dot(Vertical) - groundAltitude >= StepHeight)
				{
					continue;
				}

				float stepHeight = p.Dot(Vertical) + StepHeight + 0.0001f;
				Vector3 stepTestDir = (-n).Slide(Vertical).Normalized() * stepSearchOvershoot;
				Vector3 origin = SetAxisOf(p, Vertical, stepHeight) + stepTestDir;
				Vector3 direction = Vertical * -StepHeight;

				parameters.From = origin;
				parameters.To = origin + direction;

				using Dictionary result = spaceState.IntersectRay(parameters);

				if (result.Count == 0)
				{
					continue;
				}

				Vector3 hitPos = result["position"].AsVector3();

				Vector3 stepUpPoint = SetAxisOf(p, Vertical, hitPos.Dot(Vertical) + 0.01f) + stepTestDir;
				Vector3 stepUpPointOffset = stepUpPoint - SetAxisOf(p, Vertical, groundAltitude);

				CharBody3D.GlobalPosition += stepUpPointOffset;
				CharBody3D.Velocity = desiredVelocity;

				return true;
			}
		}

		return false;
	}

	[ScriptMethod]
	public virtual void Jump()
	{
		bool canJump = (CharBody3D.IsOnFloor() || (!_coyoteUsed && _timeSinceGrounded <= CoyoteTime)) && JumpPower > 0;
		bool playJumpSound = false;
		if (canJump)
		{
			_coyoteUsed = true;
			CharacterVelocity = SetAxisOf(CharacterVelocity, Vertical, JumpPower);
			playJumpSound = true;
			Jumped.Invoke();
		}
		if (IsSitting)
		{
			playJumpSound = true;
			Unsit();
		}
		if (playJumpSound && JumpSound != null && !JumpSound.Playing)
		{
			JumpSound?.Play();
		}
	}

	[ScriptMethod]
	public void Sit(Seat seat)
	{
		Rpc(nameof(NetSit), seat.NetworkedObjectID);
	}

	[ScriptMethod]
	public void Unsit(bool addForce = true)
	{
		Rpc(nameof(NetJumpFromSeat));

		// Reset rotation
		Quaternion = new Quaternion(Up, Vertical) * Quaternion;

		if (addForce)
		{
			Position += SeatOffset * 2;
		}
	}

	[NetRpc(AuthorityMode.Server, TransferMode = TransferMode.Reliable, CallLocal = true)]
	private async void NetSit(string seatID)
	{
		Seat? seat = (Seat?)await Root.WaitForNetObjectAsync(seatID);

		if (seat != null)
		{
			InternalSit(seat);
		}
	}

	private void InternalSit(Seat seat)
	{
		if (IsSitting && SittingIn != null && !ReferenceEquals(SittingIn, seat))
		{
			SittingIn.Occupant = null;
			SittingIn.InvokeVacated(this);
		}
		IsSitting = true;
		OverrideNetworkTransform = true;
		SetPhysicsProcess(true);
		SittingIn = seat;
		SetSeatCollisionException((seat.PhysicalRoot ?? seat).GDNode);
		seat.Occupant = this;
		seat.InvokeSat(this);
		ApplySitPose();
		Seated.Invoke(seat);
	}

	internal void FollowSeat()
	{
		if (!IsSitting || SittingIn == null) return;

		Position = SittingIn.Position + SeatOffset.Y * Up;
		if (SittingIn.SitDirectionLocked)
		{
			Quaternion = SittingIn.Quaternion;
		}
		else
		{
			Quaternion = new Quaternion(Up, SittingIn.Up) * Quaternion;
		}
	}

	private void SetSeatCollisionException(Node? node)
	{
		if (ReferenceEquals(_seatCollisionNode, node)) return;

		if (_seatCollisionNode != null && Node.IsInstanceValid(_seatCollisionNode))
		{
			CharBody3D.RemoveCollisionExceptionWith(_seatCollisionNode);
		}

		_seatCollisionNode = node;

		if (node != null)
		{
			CharBody3D.AddCollisionExceptionWith(node);
		}
	}

	private void ApplySitPose()
	{
		if (Character == null || ReferenceEquals(_sitPoseModel, Character))
		{
			return;
		}

		_sitPoseModel = Character;
		Character.SetBlendValue(CharacterModel.CharacterModelBlendEnum.Sitting, 1);
	}

	[NetRpc(AuthorityMode.Authority, TransferMode = TransferMode.Reliable, CallLocal = true)]
	private void NetJumpFromSeat()
	{
		if (IsSitting)
		{
			// Unsit the NPC
			IsSitting = false;
			OverrideNetworkTransform = false;
			_sitPoseModel = null;
			SetSeatCollisionException(null);

			if (SittingIn != null)
			{
				Seat seat = SittingIn;
				seat.Occupant = null;
				seat.InvokeVacated(this);
				SittingIn = null;
				Unseated.Invoke(seat);
			}

			Character?.SetBlendValue(CharacterModel.CharacterModelBlendEnum.Sitting, 0);
		}
	}

	[ScriptMethod]
	public void EquipTool(Tool tool)
	{
		if (IsDead) return;
		// Check if tool is already held
		if (HoldingTool != null)
		{
			if (this is Player plr)
			{
				plr.UnequipTool();
			}
			else
			{
				DropTool();
			}
		}

		Rpc(nameof(NetEquipTool), tool.NetworkedObjectID);
	}

	[NetRpc(AuthorityMode.Authority, TransferMode = TransferMode.Reliable, CallLocal = true)]
	private async void NetEquipTool(string networkID)
	{
		NetworkedObject? netObj = await Root.WaitForNetObjectAsync(networkID);

		if (netObj == null) { return; }

		Tool tool = (Tool)netObj;

		if (tool != null)
		{
			HoldingTool = tool;

			// If is authority, attach the tool
			if (HasAuthority)
			{
				tool.Holder = this;
				tool.Parent = this;
			}

			tool.InvokeEquipped();
		}
	}

	/// <summary>
	/// Attach tool to hand
	/// </summary>
	/// <param name="tool"></param>
	private async void InternalAttachTool(Tool tool)
	{
		tool.Holder = this;

		if (_toolRemoteTransform != null && Node.IsInstanceValid(_toolRemoteTransform))
		{
			_toolRemoteTransform.QueueFree();
		}

		RemoteTransform3D rt = _toolRemoteTransform = new()
		{
			UpdatePosition = true,
			UpdateRotation = true,
			UpdateScale = false
		};

		if (Character != null)
		{
			Dynamic attachment = Character.GetOrCreateAttachment(CharacterModel.CharacterAttachmentEnum.HandRight);
			attachment.GDNode.AddChild(rt, @internal: Node.InternalMode.Back);
		}

		// stick and stones
		// this is needed because GetPath doesn't update when it entered tree
		await Globals.Singleton.WaitFrame();
		if (!Node.IsInstanceValid(rt) || tool.IsDeleted) return;
		rt.Position = new Vector3(0, 0, 0);
		rt.RotationDegrees = new Vector3(0, -90, -90);
		rt.UpdateScale = false;
		rt.RemotePath = rt.GetPathTo(tool.GDNode);
	}

	internal void InternalDetachTool()
	{
		if (_toolRemoteTransform != null && Node.IsInstanceValid(_toolRemoteTransform))
		{
			_toolRemoteTransform?.QueueFree();
		}

		Character?.SetBlendValue(CharacterModel.CharacterModelBlendEnum.ToolHoldRight, 0);
	}

	[ScriptMethod, ScriptLegacyMethod("DropTools")]
	public void DropTool()
	{
		if (HoldingTool != null)
		{
			Tool tool = HoldingTool;
			if (this is Player plr)
			{
				plr.UnequipTool();
			}
			Rpc(nameof(NetDropTool), tool.NetworkedObjectID);
		}
	}

	[NetRpc(AuthorityMode.Authority, TransferMode = TransferMode.Reliable, CallLocal = true)]
	private async void NetDropTool(string id)
	{
		Tool? tool = (Tool?)await Root.WaitForNetObjectAsync(id);

		if (tool != null && tool.Droppable)
		{
			tool.Reparent(Root.Environment);
			InternalDetachTool();
			tool.InvokeDropped();
		}
	}

	[ScriptMethod]
	public void LoadAppearance(int userID)
	{
		if (Character is PolytorianModel ptm)
		{
			ptm.LoadAppearance(userID, Root.PlayerDefaults.LoadAppearanceTools);
		}
	}

	[ScriptMethod]
	public void ClearAppearance()
	{
		if (Character is PolytorianModel ptm)
		{
			ptm.ClearAppearance();
		}
	}

	[ScriptMethod]
	public void SetNavDestination(Vector3 pos)
	{
		MoveTarget = null;
		if (_navAgent == null)
		{
			_navAgentContainer = new()
			{
				TopLevel = true,
			};
			Quaternion q = Quaternion;
			Quaternion = Quaternion.Identity;
			_navAgent = new()
			{
				PathDesiredDistance = NavigationDistance,
				TargetDesiredDistance = 0.5f,
				PathMaxDistance = 3f,
			};
			Quaternion = q;

			_navAgentContainer.AddChild(_navAgent);
			GDNode3D.AddChild(_navAgentContainer);
			if (Globals.IsInGDEditor)
			{
				_navAgent.DebugEnabled = true;
			}

			_navAgent.NavigationFinished += OnNavFinished;
			NavDestinationReached = false;
		}
		_navAgent.TargetPosition = pos;
	}

	private void OnNavFinished()
	{
		_navAgentContainer?.QueueFree();
		_navAgentContainer = null;
		_navAgent = null;
		NavDestinationReached = true;
		NavFinished.Invoke();
	}

	[ScriptMethod]
	public void Respawn()
	{
		Health = MaxHealth;
		Anchored = false;
		IsDead = false;

		if (Character is PolytorianModel ptmodel)
		{
			ptmodel.StopRagdoll();
		}
		CharacterVelocity = Vector3.Zero;

		OverrideCanCollide = false;
		UpdateCollision();
	}

	[ScriptMethod]
	public void TakeDamage(float dmg)
	{
		Health -= dmg;
	}

	[ScriptMethod]
	public void Heal(float amount)
	{
		Health += amount;
	}

	[ScriptEnum]
	public enum PlayerMovementModeEnum
	{
		Default,
		Scripted
	}
}
