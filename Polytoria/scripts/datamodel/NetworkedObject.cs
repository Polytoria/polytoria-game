// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Humanizer;
using Polytoria.Attributes;
using Polytoria.Datamodel.Data;
using Polytoria.Datamodel.Interfaces;
using Polytoria.Datamodel.Resources;
using Polytoria.Formats;
using Polytoria.Networking;
using Polytoria.Networking.Synchronizers;
using Polytoria.Scripting;
using Polytoria.Shared;
using Polytoria.Shared.Misc;
using Polytoria.Utils;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static Polytoria.Datamodel.Services.NetworkService;

namespace Polytoria.Datamodel;

[Abstract]
[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.NonPublicProperties | DynamicallyAccessedMemberTypes.NonPublicFields | DynamicallyAccessedMemberTypes.NonPublicMethods)]
public partial class NetworkedObject : IScriptObject
{
	private const float DefaultUnreliableSyncInterval = 1;
	private string _name = "Instance";
	private int _sequence = 0;
	private World _game = null!;
	private bool _isReplicating = true;
	internal bool IsApplyingNetProp => !_isReplicating;
	private bool _isDeleted = false;
	private bool _isTornDown = false;
	internal int LuauObjectID;

	private ProcessList.Entry? _processEntry;
	private ProcessList.Entry? _physicsProcessEntry;

	private static readonly ConditionalWeakTable<Type, PropertyInfo[]> _editablePropertiesCache = [];
	private static readonly ConditionalWeakTable<Type, PropertyInfo[]> _scriptPropertiesCache = [];
	private static readonly ConcurrentDictionary<Type, (PropertyInfo[], PropertyInfo[])> _cleanupPropertiesCache = new();
	private static readonly ConcurrentDictionary<Node, NetworkedObject> _proxyToNetObj = new();

	private Dictionary<string, double>? _lastUnreliableSyncTime;
	private NetworkedObject? _networkParent;
	private int _parentChanges;

	internal bool InvokedEntry = false;
	private HashSet<NetworkedObject>? _nonInstanceChildren;
	private long[]? _propertySequence;
	private long[] PropertySequence => _propertySequence ??= new long[PropSyncRegistry.GetProps(GetType()).Count];

	public NetworkedObject? NetworkParent
	{
		get => _networkParent;
		set
		{
			if (value == _networkParent || value == this) return;
			if (_networkParent != null)
			{
				InvokeExitTree();
				_treeExited?.Invoke();
			}
			if (_networkParent != null && this is not Instance)
			{
				_networkParent._nonInstanceChildren?.Remove(this);
			}
			if (_networkParent is Instance preI && this is Instance selfpreI)
			{
				selfpreI.RemoveNameFromParent();
				selfpreI.RemoveLegacyNameFromParent();
				if (preI.legacyChild.TryGetValue(selfpreI.LegacyName, out Instance? current) && current == selfpreI)
					preI.legacyChild.Remove(selfpreI.LegacyName);
				preI.RemoveFromChildren(selfpreI);
				preI.InvokeChildRemoved(selfpreI);
				if (Highlight.ActiveHighlights.Count > 0 && (selfpreI is Dynamic || selfpreI is Highlight || selfpreI is IGroup))
				{
					Highlight.OnHierarchyChanged(preI);
				}
			}

			UnregisterName();
			_networkParent = value;
			int parentChange = ++_parentChanges;
			ReenforceName();

			if (_networkParent != null && this is not Instance)
			{
				(_networkParent._nonInstanceChildren ??= []).Add(this);
			}

			if (_networkParent != null)
			{
				if (!InvokedEntry)
				{
					InitEntry();
				}
				else
				{
					InvokeEnterTree();
				}

				try
				{
					PostReparent();
				}
				catch (Exception ex)
				{
					PT.PrintErr(ex);
				}

				_treeEntered?.Invoke();
			}

			// A handler of TreeEntered can move this object again, which already adds it to its new parent
			if (_parentChanges == parentChange && _networkParent is Instance postI && this is Instance selfpostI)
			{
				selfpostI.AddNameToParent();
				selfpostI.AddLegacyNameToParent();
				postI.Children.Add(selfpostI);
				selfpostI.Index = postI.Children.Count - 1;
				postI.InvokeChildAdded(selfpostI);
				if (Highlight.ActiveHighlights.Count > 0 && (selfpostI is Dynamic || selfpostI is Highlight || selfpostI is IGroup))
				{
					Highlight.OnHierarchyChanged(postI);
				}
			}
		}
	}

	public string NetworkPath
	{
		get
		{
			NetworkedObject? instance = this;
			List<string> ancestors = [];
			while (instance != null)
			{
				string name = instance.Name;
				if (instance is not Instance)
				{
					name = "+" + name;
				}
				ancestors.Add(name);
				instance = instance.NetworkParent;
			}
			ancestors.Reverse();
			return string.Join('.', ancestors);
		}
	}

	/// <summary>
	/// Godot node linked with this object
	/// </summary>
	internal Node GDNode = null!;

	/// <summary>
	/// Slot node. This is where Godot child will be added to
	/// </summary>
	internal Node SlotNode = null!;

	[Editable, ScriptProperty, SaveIgnore]
	public string Name
	{
		get => _name;
		set
		{
			if (_name == value)
			{
				return;
			}

			string setto = value;

			if (GetType().IsDefinedCached(typeof(StaticAttribute), false))
				throw new InvalidOperationException($"Cannot set Name on static type '{GetType().Name}'.");
			if (string.IsNullOrWhiteSpace(setto))
				setto = ClassName;
			if (this is Instance preI)
			{
				preI.RemoveNameFromParent();
			}
			UnregisterName();
			_name = EnforceName(setto);
			RegisterName();
			if (this is Instance postI)
			{
				postI.AddNameToParent();
			}
			_renamed?.Invoke();
			OnPropertyChanged();
		}
	}

	/// <summary>
	/// NameOverride, allows for setting name directly without restrictions, name will still be enforced
	/// </summary>
	internal string NameOverride
	{
		set
		{
			if (this is Instance preI)
			{
				preI.RemoveNameFromParent();
			}
			UnregisterName();
			_name = value;
			ReenforceName();
			if (this is Instance postI)
			{
				postI.AddNameToParent();
			}
			_renamed?.Invoke();
			OnPropertyChanged(nameof(Name));
		}
	}

	[ScriptProperty]
	public string ClassName => GetType().Name;

	[ScriptLegacyProperty("ClassName")]
	public string LegacyClassName => XmlFormat.ConvertClassName(ClassName);

	[ScriptProperty]
	public ScriptSharedTable Shared => field ??= new();

	[IgnoreCleanup]
	public World Root
	{
		get => _game;
		set
		{
			_game = value;
			if (_game != null && _game.Network != null && _game.Network.IsServer)
			{
				_game.RegisterNewNetworkedObject(this);
			}
		}
	}

	public event Action? NetPropertiesReady;
	public event Action? Deleted;

	private PTSignal<string>? _propertyChanged;
	private PTSignal? _renamed;

	[ScriptProperty, IgnoreCleanup] public PTSignal<string> PropertyChanged => _propertyChanged ??= new();
	private protected bool HasPropertyListeners => _propertyChanged is { HasConnections: true };
	[ScriptProperty, IgnoreCleanup] public PTSignal Renamed => _renamed ??= new();

	private string _networkedObjectID = "";
	private string _objectID = "";

	[ScriptProperty, CloneIgnore, SaveIgnore]
	public string NetworkedObjectID
	{
		get => _networkedObjectID;
		internal set
		{
			_networkedObjectID = value;
			Root?.RegisterNetworkedObject(this);
		}
	}

	[ScriptProperty, CloneIgnore, SaveIgnore]
	public string ObjectID
	{
		get => _objectID;
		internal set
		{
			_objectID = value;
			Root?.RegisterObject(this);
		}
	}

	// Indexed by PropSyncProp.Index. An empty slot was never synced, a synced null is stored as _syncedNull
	private object?[]? _lastSyncedValues;
	private object?[] LastSyncedValues => _lastSyncedValues ??= new object?[PropSyncRegistry.GetProps(GetType()).Count];
	private static readonly object _syncedNull = new();
	protected bool isInitialized = false;

	public bool IsDeleted
	{
		get => _isDeleted;
		private set
		{
			_isDeleted = value;
		}
	}

	public bool IsProcessRegistered => _processEntry != null;
	public bool IsPhysicsProcessRegistered => _physicsProcessEntry != null;

	/// <summary>
	/// Set to false if InvokePropReady is called manually (eg. after properties set)
	/// </summary>
	internal bool AutoInvokeReady { get; set; } = true;

	/// <summary>
	/// Set to false if prop ready should not be called on parent set (eg. when cloning)
	/// </summary>
	internal bool AutoInvokeReadyOnParent { get; set; } = true;

	/// <summary>
	/// Set to false if properties will be overrided, (eg. when loading from saves or cloning)
	/// </summary>
	internal bool CallInitOverrides { get; set; } = true;

	internal bool AutoReplicate { get; set; } = true;

	internal bool ChunkBroadcastOverride { get; set; } = false;

	/// <summary>
	/// Address used for RPCs, for objects without a network ID whose path never changes
	/// </summary>
	internal string? FixedRpcTarget { get; set; }

	internal bool DeletedAsChild { get; set; } = false;

	private bool _isDestroying;

	internal int AppliedSequence = 0;

	private HashSet<string>? _pendingProps;
	internal HashSet<string> PendingProps => _pendingProps ??= [];

	internal bool IsPropReady { get; set; } = false;

	internal bool ShouldReplicate = true;
	internal bool ShouldReplicateChild => this is not ServerHidden;

	private bool _wasReplicated;

	// Clients keep an object they already have, even if it is moved to ServerHidden later
	internal bool IsHiddenFromClients => !ShouldReplicate && !_wasReplicated;

	// If local peer id matches, is server (owns everything), or doesn't exist in server (client owns it's local thing)
	protected bool HasAuthority => Root != null && (Root.Network.LocalPeerID == NetworkAuthority || Root.Network.IsServer || !ExistInNetwork);

	/// <summary>
	/// Check if this object is ready in the network
	/// </summary>
	public bool IsNetworkReady
	{
		get
		{
			if (this is Instance i && i.IsInTemporary) return false;
			return IsPropReady;
		}
	}

	[Export, ScriptProperty]
	public bool ExistInNetwork { get; internal set; } = false;

	[ScriptLegacyProperty("ClientSpawned")]
	public bool ClientSpawned => !ExistInNetwork;

	internal int RemoteSenderId = 0;

	[SyncVar(ServerOnly = true)]
	internal int NetworkAuthority { get; set; } = 1; // Generic network authority

	[SyncVar(ServerOnly = true)]
	internal int NetPropAuthority { get; set; } = 1; // Network authority for changing properties


	private Dictionary<string, NetworkedObject>? _uniqueNames;
	internal Dictionary<string, NetworkedObject> UniqueNames => _uniqueNames ??= [];

	// Known run of taken numbers for a base name: every name from base + From up to base + (To - 1) is in UniqueNames
	private Dictionary<string, (int From, int To)>? _takenNumbers;

	private PTSignal? _treeEntered;
	private PTSignal? _treeExited;
	private PTSignal? _destroying;

	[ScriptProperty, IgnoreCleanup] public PTSignal TreeEntered => _treeEntered ??= new();
	[ScriptProperty, IgnoreCleanup] public PTSignal TreeExited => _treeExited ??= new();

	[ScriptProperty, IgnoreCleanup] public PTSignal Destroying => _destroying ??= new();

	public NetworkedObject()
	{
		RpcDispatchRegistry.WarmType(GetType());

		// Ignore if use node is false
		if (!Globals.UseNodes) return;
		Node n = CreateGDNode();
		OverrideGDNode(n);
	}

	internal void ReenforceName()
	{
		UnregisterName();
		_name = EnforceName(_name);
		RegisterName();
	}

	public bool TrySetName(string value)
	{
		if (GetType().IsDefinedCached(typeof(StaticAttribute), false)
			|| string.IsNullOrWhiteSpace(value))
			return false;

		Name = value;
		return true;
	}

	private string EnforceName(string original)
	{
		original = original.EnforceName();

		if (NetworkParent == null || (this is Instance { IsInTemporary: true }))
			return original;

		Dictionary<string, NetworkedObject> uniqueNames = NetworkParent.UniqueNames;

		// If name is not taken
		if (!uniqueNames.TryGetValue(original, out NetworkedObject? owner) || ReferenceEquals(owner, this))
		{
			return original;
		}

		(string baseName, int startNumber) = GetBaseNameAndNumber(original);

		ref (int From, int To) taken = ref CollectionsMarshal.GetValueRefOrAddDefault(NetworkParent._takenNumbers ??= [], baseName, out _);
		int first = startNumber > 0 ? startNumber + 1 : 2;
		int number = first;
		string name;

		while (true)
		{
			if (number >= taken.From && number < taken.To) number = taken.To;
			name = $"{baseName}{number}";
			if (!uniqueNames.ContainsKey(name)) break;
			number++;
		}

		if (first <= taken.To && number >= taken.From)
		{
			taken = (Math.Min(taken.From, first), number);
		}
		else if (number - first > taken.To - taken.From)
		{
			taken = (first, number);
		}

		return name;
	}

	private static (string baseName, int number) GetBaseNameAndNumber(string name)
	{
		if (string.IsNullOrEmpty(name)) return (name, 0);

		int i = name.Length - 1;
		while (i >= 0 && char.IsDigit(name[i]))
		{
			i--;
		}

		if (i == name.Length - 1) return (name, 0);

		string baseName = name[..(i + 1)];
		string numberPart = name[(i + 1)..];
		int number = int.TryParse(numberPart, out int result) ? result : 0;

		if (number == int.MaxValue)
		{
			number = 1;
		}

		return (baseName, number);
	}

	private void RegisterName()
	{
		if (NetworkParent == null || string.IsNullOrEmpty(_name)) return;
		NetworkParent.UniqueNames[_name] = this;
	}

	private void UnregisterName()
	{
		if (NetworkParent == null || string.IsNullOrEmpty(_name)) return;

		if (NetworkParent.UniqueNames.TryGetValue(_name, out NetworkedObject? currentOwner)
			&& ReferenceEquals(currentOwner, this))
		{
			NetworkParent.UniqueNames.Remove(_name);
			if (NetworkParent._takenNumbers is { } takenNumbers)
			{
				(string baseName, int number) = GetBaseNameAndNumber(_name);
				if (takenNumbers.TryGetValue(baseName, out (int From, int To) taken) && number >= taken.From && number < taken.To)
				{
					takenNumbers[baseName] = number - taken.From > taken.To - number - 1 ? (taken.From, number) : (number + 1, taken.To);
				}
			}
		}
	}

	internal NetworkedObject? GetNetObj(string networkPath)
	{
		if (string.IsNullOrEmpty(networkPath))
		{
			return null;
		}
		string[] pathParts = networkPath.Split('.');
		NetworkedObject current = this;
		int startIndex = 0;

		if (pathParts.Length > 0 && pathParts[0] == current.Name)
		{
			startIndex = 1;
		}

		for (int i = startIndex; i < pathParts.Length; i++)
		{
			if (current is not Instance instance)
			{
				return null;
			}

			string part = pathParts[i];
			NetworkedObject? found;

			if (part.StartsWith('+'))
			{
				// Non-Instance child
				found = instance.FindNonInstanceChild(part[1..]);
			}
			else
			{
				// Regular Instance child
				found = instance.FindChild(part);
			}

			if (found == null)
			{
				return null;
			}
			current = found;
		}
		return current;
	}

	internal T? GetNetObj<T>(string networkPath) where T : NetworkedObject
	{
		return (T?)GetNetObj(networkPath);
	}

	internal string GetPathTo(NetworkedObject target)
	{
		ArgumentNullException.ThrowIfNull(target);

		List<string> pathParts = [];
		NetworkedObject? current = target;

		while (current != null && current != this)
		{
			string name = current.Name;
			if (current is not Instance)
			{
				name = "+" + name;
			}
			pathParts.Add(name);
			current = current.NetworkParent;
		}

		if (current != this)
		{
			throw new InvalidOperationException($"{target.Name} is not a descendant of {Name}");
		}

		pathParts.Reverse();
		return string.Join('.', pathParts);
	}

	public NetworkedObject? FindNonInstanceChild(string name)
	{
		if (_nonInstanceChildren == null) return null;

		foreach (NetworkedObject child in _nonInstanceChildren)
		{
			if (child.Name == name)
			{
				return child;
			}
		}

		return null;
	}

	public static NetworkedObject? GetNetObjFromProxy(Node n)
	{
		if (_proxyToNetObj.TryGetValue(n, out NetworkedObject? nobj)) return nobj;
		return null;
	}

	/// <summary>
	/// Initialize the node, required to be called manually when using Game
	/// </summary>
	public void InitEntry()
	{
		if (InvokedEntry) return;
		InvokedEntry = true;

		// Assign network ID
		if (Root != null && Root.Network != null)
		{
			if (ObjectID == "")
			{
				ObjectID = Guid.NewGuid().ToString();
			}
		}

		if (this is World)
		{
			GDNode?.Name = "GameProxy";
		}
		EnterTreeRecheck();

		if (Globals.UseNodes)
		{
			EnterTree();
			Init();
			InitDefaultValues();

			if (CallInitOverrides)
				InitOverrides();

#if DEBUG
			ValidateProcessRegistration();
#endif

			if (AutoInvokeReady)
			{
				InvokePropReady();
			}
		}

		isInitialized = true;
	}

	private void InvokeDeleted()
	{
		SetProcess(false);
		SetPhysicsProcess(false);

		// The clients remove the object as a whole, so its last changes don't have to reach them
		_isTornDown = true;

		_nonInstanceChildren?.Clear();
		CancelPendingRefs();

		try
		{
			CleanupProperties();
		}
		catch (Exception ex)
		{
			PT.PrintErr(ex);
		}

		try
		{
			PreDelete();
		}
		catch (Exception ex)
		{
			PT.PrintErr("Exception when exiting: ", ex);
		}

		IsDeleted = true;
		Deleted?.Invoke();
		Root?.ReportNetworkObjectExitTree(this);
		Root?.UnregisterNetworkedObject(this);
		Root?.UnregisterObject(this);

		if (GDNode != null && _proxyToNetObj.TryRemove(GDNode, out _))
		{
			// Delete Valid Root node only
			if (Node.IsInstanceValid(GDNode) && !DeletedAsChild)
			{
				GDNode.QueueFree();
				GDNode.Dispose();
			}
		}
	}

	private sealed record DefaultInit(DatamodelMetaProp Property, object? Value);
	private static readonly ConcurrentDictionary<Type, DefaultInit[]> _defaultInitsCache = new();


	private DefaultInit[] GetDefaultInits()
	{
		Type type = GetType();

		return _defaultInitsCache.GetOrAdd(type, _ =>
		{
			Dictionary<string, DatamodelMetaProp> metaProps = DatamodelMetaRegistry.GetProps(type);

			return [.. GetEditableProperties().Select(prop =>
			{
				DefaultValueAttribute? attr = prop.GetCustomAttribute<DefaultValueAttribute>();
				if (attr == null)
					return null;

				object? val = ValidateValue(attr.DefaultValue, prop.PropertyType);
				return new DefaultInit(metaProps[prop.Name], val);
			}).Where(x => x != null).Cast<DefaultInit>()];
		});
	}

	private static object? ValidateValue(object? raw, Type targetType)
	{
		if (raw == null)
			return null;

		Type type = Nullable.GetUnderlyingType(targetType) ?? targetType;

		if (type.IsInstanceOfType(raw))
			return raw;

		if (type.IsEnum)
		{
			if (raw is string s)
				return Enum.Parse(type, s);

			return Enum.ToObject(type, raw);
		}

		return Convert.ChangeType(raw, type);
	}

	private static object? GetCopy(object? value)
	{
		return value switch
		{
			Array a => a.Clone(),
			_ => value
		};
	}

	/// <summary>
	/// Init default values (editable properties with DefaultValue attribute)
	/// </summary>
	private void InitDefaultValues()
	{
		foreach (var defaults in GetDefaultInits())
		{
			try
			{
				defaults.Property.Set(this, GetCopy(defaults.Value));
			}
			catch (Exception ex)
			{
				PT.PrintErr(ex);
			}
		}
	}

	internal static void DebugPrintLeftovers(bool p = false)
	{
		PT.Print("_proxyToNetObj: ", _proxyToNetObj.Count);
		if (p)
		{
			foreach (var item in _proxyToNetObj)
			{
				try
				{
					PT.Print(item.Value, ": ", item.Key);
				}
				catch { }
			}
		}
	}

	/// <summary>
	/// Disconnect the signals that are created on first use. Their properties have the <see cref="IgnoreCleanupAttribute"/>,
	/// because reading them would create the signal.
	/// </summary>
	private protected virtual void DisconnectSignals()
	{
		_propertyChanged?.DisconnectAll();
		_renamed?.DisconnectAll();
		_treeEntered?.DisconnectAll();
		_treeExited?.DisconnectAll();
		_destroying?.DisconnectAll();
	}

	/// <summary>
	/// Check the signals of <see cref="DisconnectSignals"/> without creating them
	/// </summary>
	private protected bool HasBaseSignalConnections =>
		HasPropertyListeners || _renamed is { HasConnections: true }
		|| _treeEntered is { HasConnections: true } || _treeExited is { HasConnections: true }
		|| _destroying is { HasConnections: true };

	private void CleanupProperties()
	{
		(PropertyInfo[] signals, PropertyInfo[] refs) = _cleanupPropertiesCache.GetOrAdd(GetType(), _ =>
		{
			PropertyInfo[] props = [.. GetScriptProperties().Where(p => !p.IsDefined(typeof(IgnoreCleanupAttribute)))];
			return ([.. props.Where(p => p.PropertyType.IsAssignableTo(typeof(PTSignal)))],
				[.. props.Where(p => p.CanWrite &&
					(p.PropertyType.IsAssignableTo(typeof(NetworkedObject)) || p.PropertyType.IsAssignableTo(typeof(RefCounted))))]);
		});

		DisconnectSignals();

		foreach (PropertyInfo propInfo in signals)
		{
			// Disconnect all signals
			object? val = propInfo.GetValue(this);
			if (val is PTSignal signal)
			{
				signal.DisconnectAll();
			}
		}

		foreach (PropertyInfo propInfo in refs)
		{
			// Null references to other NetworkedObjects
			try
			{
				propInfo.SetValue(this, null);
			}
			catch { }
		}
	}

	private void InvokeEnterTree(bool moved = true)
	{
		if (this is Instance i)
		{
			foreach (Instance item in i.GetChildren())
			{
				item.InvokeEnterTree(false);
			}
		}

		if (_nonInstanceChildren != null)
		{
			foreach (NetworkedObject item in _nonInstanceChildren)
			{
				item.InvokeEnterTree(false);
			}
		}

		try
		{
			EnterTreeRecheck(moved || this is not Dynamic);
			EnterTree();
		}
		catch (Exception ex)
		{
			PT.PrintErr(ex);
		}
	}

	private void InvokeExitTree()
	{
		try
		{
			if (this is Instance i)
			{
				foreach (Instance item in i.GetChildren())
				{
					item.InvokeExitTree();
				}
			}

			if (_nonInstanceChildren != null)
			{
				foreach (NetworkedObject item in _nonInstanceChildren)
				{
					item.InvokeExitTree();
				}
			}

			ExitTree();
		}
		catch (Exception ex)
		{
			GD.PushError(ex);
		}
	}

	/// <summary>
	/// Override this function to initialize the godot node, keep in mind this can be called later if node override is called.
	/// </summary>
	public virtual void InitGDNode() { }

	/// <summary>
	/// Override this function to initialize anything else
	/// </summary>
	public virtual void Init() { }

	/// <summary>
	/// Override this function for overriding properties after default value pass
	/// </summary>
	public virtual void InitOverrides() { }

	/// <summary>
	/// Override this function to deinitialize the object
	/// </summary>
	public virtual void PreDelete() { }

	/// <summary>
	/// Calls when object enters the tree, usually by newly inserted into the tree or is reparented
	/// </summary>
	public virtual void EnterTree() { }

	/// <summary>
	/// Calls when object exit the tree, usually by deletion or is reparented
	/// </summary>
	public virtual void ExitTree() { }

	/// <summary>
	/// Process function
	/// </summary>
	/// <param name="delta"></param>
	public virtual void Process(double delta) { }

	/// <summary>
	/// Physics process function
	/// </summary>
	/// <param name="delta"></param>
	public virtual void PhysicsProcess(double delta) { }

	/// <summary>
	/// Calls when this object has been reparented
	/// </summary>
	public virtual void PostReparent() { }

#if CREATOR
	/// <summary>
	/// Calls when this object has been inserted via creator's insert menu
	/// </summary>
	public virtual void CreatorInserted() { }
#endif

	private void EnterTreeRecheck(bool attach = true)
	{
		if (IsDeleted) return;

		// Determine should replicatte
		if (this is Instance i && i.IsDescendantOfClass<ServerHidden>())
		{
			ShouldReplicate = false;
		}
		else
		{
			ShouldReplicate = true;
		}

		if (Root != null && Root.Network != null && IsNetworkReady)
		{
			if (Root.Network.IsServer)
			{
				if (!ChunkBroadcastOverride)
				{
					BroadcastReplicate();
				}
			}
			else
			{
				FlushPendings();
			}
		}

		if (ChunkBroadcastOverride)
		{
			ChunkBroadcastOverride = false;
		}

		if (attach && GDNode != null && NetworkParent != null)
		{
			if (!Node.IsInstanceValid(NetworkParent.SlotNode)) return;
			Node? parent = GDNode.GetParentOrNull<Node>();
			if (parent == null)
			{
				NetworkParent.SlotNode.AddChild(GDNode);
			}
			else if (parent != NetworkParent.SlotNode)
			{
				GDNode.Reparent(NetworkParent.SlotNode);
			}
		}
	}

	/// <summary>
	/// Create GD Node
	/// </summary>
	/// <returns></returns>
	public virtual Node CreateGDNode()
	{
		if (GDNode != null) return GDNode;
		Node? node = Globals.LoadNetworkedObjectScene(ClassName);
		if (node != null)
		{
			return node;
		}
		return new();
	}

	/// <summary>
	/// Emits when properties are ready in network
	/// </summary>
	public virtual void Ready() { }

	internal void InvokePropReady()
	{
		// Flush pending outright (for objects that may exists before, such as SunLight/Camera)
		if (Root != null && Root.Network != null)
		{
			FlushPendings();
		}

		Root?.Network?.ReplicateSync.CountInstanceLoaded(NetworkedObjectID);

		if (IsPropReady) return;
		IsPropReady = true;

		// Send replication when ready
		if (Root != null)
		{
			if (Root.Network != null)
			{
				// Clones are sent as a chunk when they leave Temporary, but not when they leave it inside of another object
				bool missedChunk = !ExistInNetwork && IsNetworkReady && this is Instance clone && clone.IsDescendantOf(Root);
				if (Root.Network.IsServer && (AutoReplicate || missedChunk))
				{
					BroadcastReplicate();
				}
				Root.ReportNetworkObjectEnterTree(this);
			}
		}

		if (this is Instance ie)
		{
			// Invoke for children
			foreach (Instance item in ie.GetChildren())
			{
				item.InvokePropReady();
			}
		}

		NetPropertiesReady?.Invoke();
		Ready();
		Root?.ReportNetworkedObjectReady(this);
	}

	private void FlushPendings()
	{
		Root.Network.ReplicateSync.FlushPendingReplicates(this);
		Root.Network.PropSync.FlushPendingProps(this);
		Root.Network.PropSync.LookForResolvePending(this);

		if (this is Dynamic dyn)
		{
			Root.Network.TransformSync.ApplyPendingTransforms(dyn);
		}
	}

	internal static Node[] GetDescendantsInternal(Node? innerNode = null)
	{
		if (innerNode == null) return [];
		Node scanNode = innerNode;
		List<Node> nodes = [];

		foreach (Node node in scanNode.GetChildren(true))
		{
			nodes.Add(node);

			// Recursively add child instances
			if (node.GetChildCount(true) > 0)
			{
				nodes.AddRange(GetDescendantsInternal(node));
			}
		}

		return [.. nodes];
	}

	[ScriptMethod]
	public bool IsA(string className)
	{
		Type? objType = GetType();

		// Walk up the inheritance chain
		while (objType != null)
		{
			if (string.Equals(objType.Name, className, StringComparison.OrdinalIgnoreCase) ||
				string.Equals(objType.FullName, className, StringComparison.OrdinalIgnoreCase))
				return true;

			objType = objType.BaseType;

			if (objType == null || objType == typeof(NetworkedObject))
			{
				break;
			}
		}

		return false;
	}

	[ScriptLegacyMethod("IsA")]
	public bool LegacyIsA(string className)
	{
		return IsA(XmlFormat.ConvertClassName(className));
	}

	protected void OnPropertyChanged([CallerMemberName] string propertyName = "", bool syncToNet = true)
	{
		if (HasPropertyListeners)
			PropertyChanged.InvokeOne(propertyName);
		OnPropertyChangedInternal(propertyName);
		if (syncToNet)
			SyncPropToClients(propertyName);
	}

	/// <summary>
	/// Called after <see cref="PropertyChanged"/> on every change, for engine code that would otherwise connect to each object
	/// </summary>
	/// <param name="propertyName"></param>
	private protected virtual void OnPropertyChangedInternal(string propertyName) { }

	protected void SyncPropToClients(string propertyName)
	{
		// If network has not started yet, return
		if (Root?.Network?.NetInstance == null) return;

		// If root is not ready, return
		if (!Root.IsLoaded) return;

		// If during replication process or deletion, return
		if (!_isReplicating || _isTornDown) return;

		PropSyncProp? entry = PropSyncRegistry.GetProp(GetType(), propertyName);

		if (entry == null) return;

		object? current = entry.GetValue(this);

		if (!ShouldBroadcastPropChange(entry, current, out bool broadcastUnreliable))
			return;

		if (Root.Network.IsServer)
			Root.Network.PropSync.BroadcastPropUpdate(this, entry, current, broadcastUnreliable);
		else
			Root.Network.PropSync.BroadcastPropUpdateToServer(this, entry, current, broadcastUnreliable);
	}

	private bool ShouldBroadcastPropChange(PropSyncProp prop, object? current, out bool broadcastUnreliable)
	{
		bool shouldBroadcast =
			!prop.HasSyncVar
			|| (!prop.AllowAuthorWrite && !prop.ServerOnly)
			|| (prop.AllowAuthorWrite && NetworkAuthority == Root.Network.LocalPeerID)
			|| (prop.ServerOnly && Root.Network.IsServer)
			|| Root.Network.IsServer;

		broadcastUnreliable = prop.Unreliable && !Root.Network.IsServer;

		ref object? lastValue = ref LastSyncedValues[prop.Index];
		object value = current ?? _syncedNull;

		if (!broadcastUnreliable && lastValue?.Equals(value) == true) return false;

		lastValue = value;

		if (!shouldBroadcast) return false;

		if (broadcastUnreliable && !Root.Network.IsServer)
		{
			double currentTime = Time.GetTicksMsec() / 1000.0;

			if (_lastUnreliableSyncTime?.TryGetValue(prop.Name, out double lastSyncTime) == true)
			{
				double elapsed = currentTime - lastSyncTime;

				if (elapsed < DefaultUnreliableSyncInterval)
				{
					return false;
				}
			}

			(_lastUnreliableSyncTime ??= [])[prop.Name] = currentTime;
		}

		return true;
	}

	/// <summary>
	/// Get sequence of property name
	/// </summary>
	/// <param name="prop"></param>
	/// <returns></returns>
	internal long GetSequenceForProp(PropSyncProp prop)
	{
		return ++PropertySequence[prop.Index];
	}

	/// <summary>
	/// Let the next change of an unreliable property through, even if the last one was sent just before
	/// </summary>
	private protected void SkipUnreliableSyncInterval(string propertyName)
	{
		_lastUnreliableSyncTime?.Remove(propertyName);
	}

	/// <summary>
	/// Compare sequence with the property
	/// </summary>
	/// <param name="prop"></param>
	/// <param name="sequence"></param>
	/// <returns></returns>
	internal bool CompareSequenceForProp(PropSyncProp prop, long sequence)
	{
		long[] sequences = PropertySequence;

		if (sequence > sequences[prop.Index])
		{
			sequences[prop.Index] = sequence;
			return true;
		}

		return false;
	}

	private void BroadcastReplicate()
	{
		SendNetReplicate(true);
	}

	private void SendNetReplicate(bool isSyncOnce = false)
	{
		if (Root.Network == null) { return; }
		Root.Network.ReplicateSync.SendNetReplicate(this, isSyncOnce);
		ExistInNetwork = true;
	}

	internal NetReplicateData GetNetReplicateData(string parentPath)
	{
		_sequence++;
		_wasReplicated = true;
		return new NetReplicateData
		{
			Name = Name,
			ClassName = ClassName,
			Authority = NetworkAuthority,
			Props = GetNetPropReplicateData(),
			ParentNodePath = parentPath,
			ParentNodeID = NetworkParent?.NetworkedObjectID ?? "",
			NetworkID = NetworkedObjectID,
			Index = this is Instance i ? i.Index : 0,
			Sequence = _sequence
		};
	}

	internal void RecvReplicate(NetReplicateData data)
	{
		string objName = data.Name;
		string className = data.ClassName;
		int authority = data.Authority;
		NetPropReplicateData[] props = data.Props;

		NetworkedObject? existingObj;

		if (this is Instance i3)
		{
			existingObj = i3.FindChild(objName);
		}
		else
		{
			existingObj = FindNonInstanceChild(objName);
		}

		if (existingObj == null || (existingObj.ExistInNetwork && existingObj.NetworkedObjectID != data.NetworkID))
		{
			NetworkedObject? sameID = Root.GetNetObjectFromID(data.NetworkID);
			existingObj = sameID != null && sameID.ExistInNetwork ? sameID : null;
		}

		if (existingObj == this) return;

		if (existingObj != null)
		{
			NetworkedObject netObj = existingObj;

			// Decline any packet with a sequence number older or equal to the latest applied.
			if (data.Sequence <= netObj.AppliedSequence) return;

			if (netObj.NetworkParent != this)
			{
				netObj.NetworkParent = this;
			}

			netObj.Root = Root;
			netObj.ExistInNetwork = true;
			netObj.AutoInvokeReady = false;
			netObj.NetworkedObjectID = data.NetworkID;
			netObj.AppliedSequence = data.Sequence;
			if (netObj is Instance i)
			{
				i.Index = data.Index;
			}
			netObj.SetNetworkAuthority(authority, false);
			if (data.Transform != null && data.IsSyncOnce && netObj is Dynamic)
			{
				Root.Network.TransformSync.QueueReplicateTransform(data.NetworkID, data.Transform);
			}

			netObj.ApplyNetProps(props, data.IsSyncOnce);
			return;
		}

		NetworkedObject? netobj = Globals.LoadNetworkedObject(className);

		if (netobj == null)
		{
			PT.Print("Unknown class: " + className);
			return;
		}

		netobj.Root = Root;
		netobj.NameOverride = objName;
		netobj.ExistInNetwork = true;
		netobj.NetworkedObjectID = data.NetworkID;
		netobj.AutoInvokeReady = false;
		netobj.AppliedSequence = data.Sequence;
		if (netobj is Instance i2)
		{
			i2.Index = data.Index;
		}
		netobj.SetNetworkAuthority(authority, false);
		netobj.NetworkParent = this;
		if (data.Transform != null && data.IsSyncOnce && netobj is Dynamic)
		{
			Root.Network.TransformSync.QueueReplicateTransform(data.NetworkID, data.Transform);
		}

		netobj.ApplyNetProps(props, data.IsSyncOnce);
	}

	public void SetNetworkAuthority(int peerID, bool recursive = true)
	{
		if (NetworkAuthority != peerID && ShouldReplicate && NetworkedObjectID != "" && Root?.Network?.IsServer == true)
		{
			_sequence++;
			Rpc(nameof(NetRecvNetworkAuthority), peerID, _sequence);
		}
		NetworkAuthority = peerID;
		if (recursive)
		{
			foreach (NetworkedObject item in GetNetworkedChildren())
			{
				item.SetNetworkAuthority(peerID, true);
			}
		}
	}

	[NetRpc(AuthorityMode.Server, TransferMode = TransferMode.Reliable)]
	private void NetRecvNetworkAuthority(int peerID, int sequence)
	{
		if (sequence <= AppliedSequence) return;
		AppliedSequence = sequence;
		SetNetworkAuthority(peerID, false);
	}

	internal NetworkedObject[] GetNetworkDescendants()
	{
		List<NetworkedObject> instances = [];

		if (_nonInstanceChildren != null) instances.AddRange(_nonInstanceChildren);

		if (this is Instance i)
		{
			foreach (Instance child in i.Children)
			{
				instances.Add(child);
				// Recursively add descendants
				instances.AddRange(child.GetNetworkDescendants());
			}
		}

		return [.. instances];
	}

	internal NetworkedObject[] GetReplicateDescendants()
	{
		List<NetworkedObject> instances = [];
		AddReplicateDescendants(instances);
		return [.. instances];
	}

	private void AddReplicateDescendants(List<NetworkedObject> instances)
	{
		if (!ShouldReplicateChild) return;

		if (_nonInstanceChildren != null) instances.AddRange(_nonInstanceChildren);

		if (this is Instance i)
		{
			foreach (Instance child in i.Children)
			{
				instances.Add(child);
				child.AddReplicateDescendants(instances);
			}
		}
	}

	internal NetworkedObject[] GetNetworkedChildren()
	{
		List<NetworkedObject> instances = [];

		if (this is Instance i)
		{
			instances.AddRange(i.Children);
		}
		if (_nonInstanceChildren != null) instances.AddRange(_nonInstanceChildren);

		return [.. instances];
	}

	public void NetSendAllPropUpdate(int toPeerId)
	{
		Root.Network.PropSync.NetSendAllPropUpdate(this, toPeerId);
	}

	/// <summary>
	/// Apply network properties after first replication
	/// </summary>
	/// <param name="props"></param>
	/// <param name="isSyncOnce"></param>
	public void ApplyNetProps(NetPropReplicateData[] props, bool isSyncOnce)
	{
		foreach (NetPropReplicateData prop in props)
		{
			try
			{
				RecvPropUpdate(prop.Index, prop.ValueRaw, prop.Sequence);
			}
			catch (Exception ex)
			{
				PT.PrintErr(Name, " ", ex);
			}
		}
		if (isSyncOnce)
		{
			InvokePropReady();
		}
	}

	public NetPropReplicateData[] GetNetPropReplicateData()
	{
		Dictionary<string, PropSyncProp> entries = PropSyncRegistry.GetProps(GetType());

		List<NetPropReplicateData> replicateData = new(entries.Count);

		foreach (PropSyncProp entry in entries.Values)
		{
			byte[]? valueRaw;

			if (entry.SerializeFrom != null)
			{
				valueRaw = entry.SerializeFrom(this);
			}
			else
			{
				object? value = entry.GetValue(this);

				if (value is NetworkedObject nobj)
				{
					value = nobj.GetObjectRef();
				}

				valueRaw = value != null ? entry.Serialize(value) : null;
			}

			if (valueRaw != null)
			{
				replicateData.Add(new NetPropReplicateData
				{
					Index = (ushort)entry.Index,
					ValueRaw = valueRaw,
					Sequence = GetSequenceForProp(entry)
				});
			}
		}

		return [.. replicateData];
	}

	public NetPropNetworkedObjectRef? GetObjectRef()
	{
		return new()
		{ NetID = NetworkedObjectID };
	}

	internal void RecvPropUpdate(int propIndex, byte[] propValueRaw, long sequence)
	{
		PropSyncProp? entry = PropSyncRegistry.GetProp(GetType(), propIndex);

		if (entry == null) return;

		// Check sequence
		if (sequence != -1 && !CompareSequenceForProp(entry, sequence))
		{
			return;
		}

		object? deserialized;
		try
		{
			deserialized = entry.Deserialize(propValueRaw);
		}
		catch (Exception ex)
		{
			PT.PrintErr("Failed to deserialize prop ", entry.Name, " on ", GetType().Name, ": ", ex);
			return;
		}

		if (entry.IsObjectRef)
		{
			if (propValueRaw.Length == 0)
			{
				SetPropNoReplicate(entry, null);
				return;
			}

			if (deserialized is NetPropNetworkedObjectRef nref && !string.IsNullOrEmpty(nref.NetID))
			{
				NetworkedObject? refObj = Root.GetNetObjectFromID(nref.NetID);
				if (refObj == null)
				{
					PendingProps.Add(entry.Name);
					Root.Network.PropSync.PendingRefs.Add(this, entry, nref.NetID);
				}
				else
				{
					SetPropNoReplicate(entry, refObj);
				}
			}
			return;
		}

		SetPropNoReplicate(entry, deserialized);
	}

	internal void SetPropNoReplicate(PropSyncProp prop, object? value)
	{
		if (prop.IsObjectRef) Root.Network.PropSync.PendingRefs.Cancel(this, prop);

		_isReplicating = false;
		try
		{
			if (Root.Network.IsServer || NetworkPropSync.CheckPropHasAuthority(prop, this, Root.Network.LocalPeerID))
				LastSyncedValues[prop.Index] = value ?? _syncedNull;
			else
				_lastSyncedValues?[prop.Index] = null;
			prop.SetValue(this, value);
		}
		catch (InvalidOperationException) { }
		catch (Exception ex)
		{
			PT.PrintErr(ex);
		}
		_pendingProps?.Remove(prop.Name);
		_isReplicating = true;
	}

	private void CancelPendingRefs()
	{
		if (_pendingProps == null) return;

		foreach (string name in _pendingProps)
		{
			if (PropSyncRegistry.GetProp(GetType(), name) is PropSyncProp prop)
			{
				Root?.Network?.PropSync.PendingRefs.Cancel(this, prop);
			}
		}
		_pendingProps.Clear();
	}

	public T New<T>(NetworkedObject? parent = null) where T : NetworkedObject
	{
		NetworkedObject obj = NewInternal(typeof(T).Name, parent, Root);
		return (T)obj;
	}

	public static NetworkedObject? NewFromScript([ScriptingCaller] Script caller, string className, NetworkedObject? parent = null)
	{
		return NewInternal(className, parent, caller.Root);
	}

	protected static NetworkedObject NewInternal(string className, NetworkedObject? parent = null, World? root = null)
	{
		NetworkedObject netObj = Globals.LoadNetworkedObject(className) ?? throw new Exception(className + " doesn't exist");

		if (!netObj.GetType().IsDefinedCached(typeof(InstantiableAttribute), false))
		{
			netObj.Delete();
			throw new Exception(className + " is not Instantiable");
		}

		if (parent != null)
		{
			netObj.Root = parent.Root;
			netObj.SetNetworkParent(parent);
		}
		else if (root != null)
		{
			netObj.Root = root;
			if (netObj is not BaseAsset)
			{
				netObj.AutoInvokeReady = false;
				netObj.SetNetworkParent(root.TemporaryContainer);
			}
		}

		return netObj;
	}

	[ScriptMethod]
	public NetworkedObject Clone(NetworkedObject? parent = null)
	{
		return CloneInternal(parent, new CloneReferences(this));
	}

	private NetworkedObject CloneInternal(NetworkedObject? parent, CloneReferences references)
	{
		bool isRoot = references.Source == this;
		NetworkedObject clonedRoot = NewInternal(ClassName, null, Root)!;
		references.Clones[this] = clonedRoot;

		// Disable auto replicate on instances
		// NOTE: This could be reworked so it sends a chunk of networked objects.
		if (clonedRoot is Instance pi)
		{
			pi.AutoReplicate = false;
		}

		if (this is Instance ti)
		{
			foreach (Instance item in ti.GetChildren())
			{
				item.CloneInternal(clonedRoot, references);
			}
		}

		// Don't call init overrides, copy properties will overrides
		clonedRoot.CallInitOverrides = false;

		CopyProperties(this, clonedRoot, references);

		// Reassign model root
		if (clonedRoot is Instance i && this is Instance si && si.LinkedModel != null)
		{
			foreach (Instance item in i.GetDescendants())
			{
				item.ModelRoot ??= i;
			}
		}

		bool callReady = false;
		if (parent != null)
		{
			// Override invoke ready, we'll call them later in this function
			clonedRoot.AutoInvokeReadyOnParent = false;
			clonedRoot.SetNetworkParent(parent);
			clonedRoot.Name = Name;
			callReady = true;
		}

		if (this is Dynamic d && clonedRoot is Dynamic nd)
		{
			d.CopyTransformTo(nd, asGlobal: isRoot);
		}

		if (isRoot)
		{
			references.AssignDeferred();
		}

		if (callReady)
		{
			// All properties are ready
			clonedRoot.InvokePropReady();
		}

		return clonedRoot;
	}

	private static void CopyProperties(NetworkedObject from, NetworkedObject to, CloneReferences references)
	{
		to.Root = from.Root;

		foreach (DatamodelMetaProp prop in DatamodelMetaRegistry.GetCloneProps(from.GetType()))
		{
			try
			{
				object? val = prop.Get(from);

				// Handle assets (ignore filelinks)
				if (val is BaseAsset baseAsset && val is not FileLinkAsset)
				{
					NetworkedObject cloned = baseAsset.Clone();
					prop.Set(to, cloned);
				}
				// Handle referenced child
				else if (val is Instance i && from is Instance fi && i.IsDescendantOf(fi))
				{
					string origin = from.GetPathTo(i);
					NetworkedObject? newObj = to.GetNetObj(origin);
					prop.Set(to, newObj);
				}
				// Handle references to other parts of the cloned tree
				else if (val is Instance target && references.IsCloned(target) && !references.HasOuterReference(from))
				{
					references.Defer(to, prop, target);
				}
				// Handle IData copy
				else if (val is IData d)
				{
					prop.Set(to, d.Clone());
				}
				else
				{
					prop.Set(to, val);
				}
			}
			catch (Exception ex)
			{
				GD.PushError(ex);
			}
		}
	}

	/// <summary>
	/// References between the objects of a single clone operation. The target may be cloned after the object that refers to it,
	/// and setters such as those of <see cref="Weld"/> read its transform, so they are assigned once the whole tree is in place.
	/// </summary>
	private sealed class CloneReferences(NetworkedObject source)
	{
		private readonly List<(NetworkedObject Owner, DatamodelMetaProp Prop, Instance Target)> _deferred = [];

		public readonly NetworkedObject Source = source;
		public readonly Dictionary<NetworkedObject, NetworkedObject> Clones = new(ReferenceEqualityComparer.Instance);

		public bool IsCloned(Instance target)
		{
			return target == Source || (Source is Instance root && target.IsDescendantOf(root));
		}

		/// <summary>
		/// Such objects are copied as they are. A copy of a single welded part has to stay loose, with only one end of the copied
		/// weld remapped it would pull the part outside of the tree along.
		/// </summary>
		public bool HasOuterReference(NetworkedObject obj)
		{
			return DatamodelMetaRegistry.GetProps(obj.GetType()).Values
				.Any(prop => prop.IsObjectRef && prop.Get(obj) is Instance target && !IsCloned(target));
		}

		public void Defer(NetworkedObject owner, DatamodelMetaProp prop, Instance target)
		{
			_deferred.Add((owner, prop, target));
		}

		public void AssignDeferred()
		{
			foreach ((NetworkedObject owner, DatamodelMetaProp prop, Instance target) in _deferred)
			{
				try
				{
					prop.Set(owner, Clones.GetValueOrDefault(target, target));
				}
				catch (Exception ex)
				{
					PT.PrintErr(ex);
				}
			}
		}
	}

	public void Rpc(string methodName, params object?[]? args)
	{
		RpcDispatchEntry entry = RpcDispatchRegistry.GetEntry(GetType(), methodName, out int methodId);

		if (Root == null || Root.Network == null || Root.Network.NetInstance == null)
		{
			entry.InvokeLocal(this, args);
			return;
		}

		if (entry.CallLocal)
		{
			entry.InvokeLocal(this, args);
		}

		byte[] msg = BuildRpcPacket(methodId, true, args);

		if (Globals.UseLogRPC)
		{
			PT.Print($"RPC {methodName} ({msg.Length.Bytes().Kilobytes}kb) ({args?.Length ?? 0} args)");
		}

		if (Root.Network.IsServer)
		{
			if (entry.TransferMode == TransferMode.Reliable && entry.TransferChannel == 0)
			{
				Root.Network.PropSync.BroadcastBatchedProps();
			}
			Root.Network.NetInstance.BroadcastMessage(msg, entry.TransferMode, entry.TransferChannel);
		}
		else
		{
			Root.Network.NetInstance.SendMessage(1, msg, entry.TransferMode, entry.TransferChannel);
		}
	}

	private string ProcessRpcTarget()
	{
		if (FixedRpcTarget != null) return FixedRpcTarget;
		// If this is marked as no sync, use network path instead. as ID will not be available
		if (GetType().IsDefinedCached(typeof(NoSyncAttribute), true)) return NetworkPath;
		return string.IsNullOrEmpty(NetworkedObjectID) ? NetworkPath : "i:" + NetworkedObjectID;
	}

	public void RpcId(int id, string methodName, params object?[]? args)
	{
		RpcDispatchEntry entry = RpcDispatchRegistry.GetEntry(GetType(), methodName, out int methodId);

		if (Root == null || Root.Network == null || Root.Network.NetInstance == null)
		{
			entry.InvokeLocal(this, args);
			return;
		}

		if (entry.CallLocal && id == Root.Network.LocalPeerID)
		{
			entry.InvokeLocal(this, args);
		}

		if (id == 1 && Root.Network.IsServer) return;

		byte[] msg = BuildRpcPacket(methodId, false, args);

		if (Globals.UseLogRPC)
		{
			PT.Print($"RPCID {id} {methodName} ({msg.Length.Bytes().Kilobytes}kb) ({args?.Length ?? 0} args)");
		}
		if (Root.Network.IsServer && entry.TransferMode == TransferMode.Reliable && entry.TransferChannel == 0)
		{
			Root.Network.PropSync.BroadcastBatchedProps();
		}
		Root.Network.NetInstance.SendMessage(id, msg, entry.TransferMode, entry.TransferChannel);
	}

	[ScriptMethod]
	public async void Destroy(float time = 0f)
	{
		if (time != 0)
		{
			await Globals.Singleton.WaitAsync(time);
		}

		InternalDestroy(false);
	}

	internal void DeleteNow()
	{
		InternalDestroy(false);
	}

	internal void ForceDelete()
	{
		InternalDestroy(true);
	}

	internal void InternalDestroy(bool forceDestroy)
	{
		if (_isDestroying) return;

		// Cleared again when a handler or a child throws, so the object can still be destroyed later
		_isDestroying = true;
		try
		{
			Teardown(forceDestroy);
		}
		finally
		{
			_isDestroying = false;
		}
	}

	private void Teardown(bool forceDestroy)
	{
		if (GetType().IsDefinedCached(typeof(StaticAttribute), false) && !forceDestroy) throw new InvalidOperationException("Cannot destroy a static class");
		if (GetType().IsDefinedCached(typeof(InternalAttribute), false) && !forceDestroy) throw new InvalidOperationException("Cannot destroy an internal class");
		if (this is Player && !forceDestroy) throw new InvalidOperationException("Cannot destroy a player, use Kick instead.");
		if (IsDeleted) return;

		_destroying?.Invoke();

		NetworkedObject? parent = NetworkParent;

		if (parent != null && parent is Instance prei)
		{
			prei.InvokeChildDeleting(this);
		}

		// Propagate deletion
		foreach (NetworkedObject item in GetNetworkedChildren())
		{
			item.DeletedAsChild = true;
			item.InternalDestroy(forceDestroy);
		}

		InvokeDeleted();
		NetworkParent = null;

		if (parent != null && parent is Instance i)
		{
			i.InvokeChildDeleted(this);
		}

		// Send remove command explicitly to make sure it's in order
		if (Root != null && Root.Network != null && Root.Network.IsServer && !DeletedAsChild)
		{
			Root.Network.ReplicateSync.SendNetReplicateRemove(this);
		}
	}

	public NetworkedObject? GetParent()
	{
		return NetworkParent;
	}

	internal void SetNetworkParent(NetworkedObject newParent, bool force = false)
	{
		if (this is Instance ri && newParent is Instance pi)
		{
			if (force)
				ri.ParentOverride = pi;
			else
				ri.Parent = pi;
		}
		else
		{
			NetworkParent = newParent;
		}
	}

	internal void OverrideGDNode(Node to)
	{
		// Ignore if use node is false
		if (!Globals.UseNodes) return;

		if (GDNode != null)
		{
			_proxyToNetObj.TryRemove(GDNode, out _);
			GDNode.QueueFree();
		}
		GDNode = to;
		SlotNode = to;
		_proxyToNetObj[to] = this;
		InitGDNode();
	}

	private void RunProcess(double delta)
	{
		if (IsDeleted) return;
		try
		{
			Process(delta);
		}
		catch (Exception ex)
		{
			PT.PrintErr(ex);
		}
	}

	private void RunPhysicsProcess(double delta)
	{
		if (IsDeleted) return;
		try
		{
			PhysicsProcess(delta);
		}
		catch (Exception ex)
		{
			PT.PrintErr(ex);
		}
	}

	public void SetProcess(bool enabled)
	{
		if (IsDeleted) return;

		if (enabled)
		{
			_processEntry ??= Globals.ObjectProcess.Add(RunProcess);
		}
		else if (_processEntry != null)
		{
			Globals.ObjectProcess.Remove(_processEntry);
			_processEntry = null;
		}
	}

	public void SetPhysicsProcess(bool enabled)
	{
		if (IsDeleted) return;

		if (enabled)
		{
			_physicsProcessEntry ??= Globals.ObjectPhysicsProcess.Add(RunPhysicsProcess);
		}
		else if (_physicsProcessEntry != null)
		{
			Globals.ObjectPhysicsProcess.Remove(_physicsProcessEntry);
			_physicsProcessEntry = null;
		}
	}

	protected byte[] BuildRpcPacket(string methodName, params object?[] args)
	{
		return BuildRpcPacket(RpcDispatchRegistry.GetMethodId(GetType(), methodName), false, args);
	}

	private byte[] BuildRpcPacket(int methodId, bool broadcastAll, object?[]? args)
	{
		string stackTrace = "";

#if DEBUG
		if (Globals.UseNetTrace)
		{
			stackTrace = System.Environment.StackTrace;
		}
#endif

		return InternalNetMsg.SerializeRpc(broadcastAll, ProcessRpcTarget(), methodId, args ?? [], stackTrace);
	}

	[ScriptMethod]
	public void Delete(float time = 0f) => Destroy(time);


	[ScriptMetamethod(ScriptObjectMetamethod.ToString)]
	public static string ToString(NetworkedObject? obj)
	{
		if (obj == null) return "<NetworkedObject>";
		return "<" + obj.ClassName + ":" + obj.Name + ">";
	}

	[ScriptMetamethod(ScriptObjectMetamethod.Eq)]
	public static bool MetamethodEquals(object? a, object? b) => a is NetworkedObject netobj && netobj.Equals(b);

	internal IEnumerable<PropertyInfo> GetEditableProperties()
	{
#pragma warning disable IL2070 // Reflection access is already defined
		return _editablePropertiesCache.GetOrAdd(GetType(), static type =>
		[.. type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.FlattenHierarchy).Where(p => p.IsDefined(typeof(EditableAttribute)))]
		);
#pragma warning restore IL2070 // 'this' argument does not satisfy 'DynamicallyAccessedMembersAttribute' in call to target method. The parameter of method does not have matching annotations.
	}

	internal IEnumerable<PropertyInfo> GetScriptProperties()
	{
#pragma warning disable IL2070 // Reflection access is already defined
		return _scriptPropertiesCache.GetOrAdd(GetType(), static type =>
		[.. type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.FlattenHierarchy).Where(p => p.IsDefined(typeof(ScriptPropertyAttribute)) || p.IsDefined(typeof(ScriptLegacyPropertyAttribute)))]
		);
#pragma warning restore IL2070 // 'this' argument does not satisfy 'DynamicallyAccessedMembersAttribute' in call to target method. The parameter of method does not have matching annotations.
	}

	public override bool Equals(object? obj)
	{
		if (ReferenceEquals(this, obj)) return true;
		if (obj is not NetworkedObject netobj || ExistInNetwork != netobj.ExistInNetwork) return false;

		// IDs are assigned late, objects without one are only equal to themselves
		string id = ExistInNetwork ? NetworkedObjectID : ObjectID;
		return id != "" && id == (ExistInNetwork ? netobj.NetworkedObjectID : netobj.ObjectID);
	}

	public override int GetHashCode()
	{
		return base.GetHashCode();
	}

#if DEBUG
	private void ValidateProcessRegistration()
	{
		const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

		var declaredProcess = GetType().GetMethod(nameof(Process), flags);
		var declaredPhysics = GetType().GetMethod(nameof(PhysicsProcess), flags);

		bool declaresProcess = declaredProcess != null && declaredProcess.DeclaringType != typeof(NetworkedObject);
		bool declaresPhysics = declaredPhysics != null && declaredPhysics.DeclaringType != typeof(NetworkedObject);

		if (declaresProcess && !IsProcessRegistered)
		{
			PT.PrintWarn($"{ClassName} declares Process() but doesn't call SetProcess(true)");
		}

		if (declaresPhysics && !IsPhysicsProcessRegistered)
		{
			PT.PrintWarn($"{ClassName} declares PhysicsProcess() but doesn't call SetPhysicsProcess(true)");
		}
	}
#endif
}
