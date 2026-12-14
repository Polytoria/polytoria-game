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
	internal int LuauObjectID;

	private bool _processRegistered = false;
	private bool _physicsProcessRegistered = false;

	private static readonly ConditionalWeakTable<Type, PropertyInfo[]> _editablePropertiesCache = [];
	private static readonly ConditionalWeakTable<Type, PropertyInfo[]> _scriptPropertiesCache = [];
	private static readonly ConcurrentDictionary<Type, (PropertyInfo[], PropertyInfo[])> _cleanupPropertiesCache = new();
	private static readonly ConcurrentDictionary<NetworkedObject, Node> _netObjToProxy = new();
	private static readonly ConcurrentDictionary<Node, NetworkedObject> _proxyToNetObj = new();

	private Dictionary<string, double>? _lastUnreliableSyncTime;
	private NetworkedObject? _networkParent;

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
				if (preI.legacyChild?.TryGetValue(selfpreI.LegacyName, out Instance? current) == true && current == selfpreI)
					preI.legacyChild.Remove(selfpreI.LegacyName);
				List<Instance> siblings = preI.Children;
				int childIdx = 0;
				while (childIdx < siblings.Count && !ReferenceEquals(siblings[childIdx], selfpreI)) childIdx++;
				if (childIdx < siblings.Count) siblings.RemoveAt(childIdx);
				preI.ChildRemovedSignal?.InvokeOne(selfpreI);
				if (Highlight.ActiveHighlights.Count > 0 && (selfpreI is Dynamic || selfpreI is Highlight || selfpreI is IGroup))
				{
					Highlight.ScheduleHierarchyRefresh();
				}
			}

			UnregisterName();
			_networkParent = value;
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

			if (_networkParent is Instance postI && this is Instance selfpostI)
			{
				selfpostI.AddNameToParent();
				selfpostI.AddLegacyNameToParent();
				postI.Children.Add(selfpostI);
				selfpostI.Index = postI.Children.Count - 1;
				postI.ChildAddedSignal?.InvokeOne(selfpostI);
				if (Highlight.ActiveHighlights.Count > 0 && (selfpostI is Dynamic || selfpostI is Highlight || selfpostI is IGroup))
				{
					Highlight.ScheduleHierarchyRefresh();
				}
			}
		}
	}

	public string NetworkPath => BuildPath(null);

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
	public ScriptSharedTable Shared { get => field ??= new(); private set; }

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

	// Most scene objects never expose these signals. Dispatch and cleanup must not create them.
	private PTSignal<string>? _propertyChanged;
	private PTSignal? _renamed;
	private PTSignal? _treeEntered;
	private PTSignal? _treeExited;
	private PTSignal? _destroying;

	[ScriptProperty, IgnoreCleanup] public PTSignal<string> PropertyChanged { get => _propertyChanged ??= new(); private set => _propertyChanged = value; }
	[ScriptProperty, IgnoreCleanup] public PTSignal Renamed { get => _renamed ??= new(); private set => _renamed = value; }
	[ScriptProperty, IgnoreCleanup] public PTSignal TreeEntered { get => _treeEntered ??= new(); private set => _treeEntered = value; }
	[ScriptProperty, IgnoreCleanup] public PTSignal TreeExited { get => _treeExited ??= new(); private set => _treeExited = value; }
	[ScriptProperty, IgnoreCleanup] public PTSignal Destroying { get => _destroying ??= new(); private set => _destroying = value; }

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

	private Dictionary<string, object?>? _lastSyncedValues;
	protected bool isInitialized = false;

	public bool IsDeleted
	{
		get => _isDeleted;
		private set
		{
			_isDeleted = value;
		}
	}

	public bool IsProcessRegistered => _processRegistered;
	public bool IsPhysicsProcessRegistered => _physicsProcessRegistered;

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

	internal bool DeletedAsChild { get; set; } = false;

	internal int AppliedSequence = 0;

	private HashSet<string>? _pendingProps;
	internal HashSet<string> PendingProps => _pendingProps ??= [];

	internal bool IsPropReady { get; set; } = false;

	internal bool ShouldReplicate = true;
	internal bool ShouldReplicateChild => this is not ServerHidden;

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
	private Dictionary<string, int>? _nameCounters;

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

		int lowestAvailable = startNumber > 0 ? startNumber + 1 : 2;
		ref int number = ref lowestAvailable;
		if (startNumber <= 1)
		{
			number = ref CollectionsMarshal.GetValueRefOrAddDefault(NetworkParent._nameCounters ??= [], baseName, out bool exists);
			if (!exists) number = 2;
		}

		string candidate = $"{baseName}{number}";
		while (uniqueNames.ContainsKey(candidate))
		{
			number++;
			candidate = $"{baseName}{number}";
		}

		return candidate;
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
		int number = int.TryParse(name.AsSpan(i + 1), out int result) ? result : 0;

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
			if (NetworkParent._nameCounters is { } counters)
			{
				(string baseName, int number) = GetBaseNameAndNumber(_name);
				if (number >= 2 && counters.GetValueOrDefault(baseName) > number) counters[baseName] = number;
			}
		}
	}

	internal NetworkedObject? GetNetObj(string networkPath)
	{
		if (string.IsNullOrEmpty(networkPath))
		{
			return null;
		}
		ReadOnlySpan<char> remaining = networkPath;
		NetworkedObject? current = this;
		int separator = remaining.IndexOf('.');
		if (separator < 0 && networkPath == Name) return this;

		// Network paths may be absolute or relative to this object.
		if (separator >= 0 && remaining[..separator].SequenceEqual(Name))
		{
			remaining = remaining[(separator + 1)..];
			separator = remaining.IndexOf('.');
		}
		while (current is Instance instance)
		{
			ReadOnlySpan<char> part = separator < 0 ? remaining : remaining[..separator];
			current = !part.IsEmpty && part[0] == '+' ? instance.FindNonInstanceChild(part[1..]) : instance.FindChild(part);
			if (separator < 0) return current;
			remaining = remaining[(separator + 1)..];
			separator = remaining.IndexOf('.');
		}
		return null;
	}

	internal T? GetNetObj<T>(string networkPath) where T : NetworkedObject
	{
		return (T?)GetNetObj(networkPath);
	}

	internal string GetPathTo(NetworkedObject target)
	{
		ArgumentNullException.ThrowIfNull(target);
		return target.BuildPath(this);
	}

	private string BuildPath(NetworkedObject? ancestor)
	{
		if (ancestor == this) return string.Empty;
		if (NetworkParent == ancestor && this is Instance) return Name;
		int length = -1; // No leading separator.
		for (NetworkedObject? current = this; current != ancestor; current = current.NetworkParent)
		{
			if (current == null)
				throw new InvalidOperationException($"{Name} is not a descendant of {ancestor!.Name}");
			length += current.Name.Length + (current is Instance ? 1 : 2);
		}

		// Fill from the leaf back to the root without allocating a list or prefixed names.
		return string.Create(length, this, static (path, current) =>
		{
			int index = path.Length;
			while (true)
			{
				index -= current.Name.Length;
				current.Name.AsSpan().CopyTo(path[index..]);
				if (current is not Instance) path[--index] = '+';
				if (index == 0) break;
				path[--index] = '.';
				current = current.NetworkParent!;
			}
		});
	}

	public NetworkedObject? FindNonInstanceChild(string name)
	{
		return name == null ? null : FindNonInstanceChild(name.AsSpan());
	}

	private NetworkedObject? FindNonInstanceChild(ReadOnlySpan<char> name)
	{
		if (_nonInstanceChildren == null) return null;
		foreach (NetworkedObject child in _nonInstanceChildren)
		{
			if (name.SequenceEqual(child.Name))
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

		_nonInstanceChildren?.Clear();
		_pendingProps?.Clear();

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

		if (_netObjToProxy.Remove(this, out var gdn))
		{
			// Delete Valid Root node only
			if (Node.IsInstanceValid(gdn) && !DeletedAsChild)
			{
				gdn.QueueFree();
				gdn.Dispose();
			}
			_proxyToNetObj.Remove(gdn, out _);
		}
	}

	private readonly record struct DefaultInit(Action<NetworkedObject, object?> SetValue, object? Value);
	private static readonly ConcurrentDictionary<Type, DefaultInit[]> _defaultInitsCache = new();

	private DefaultInit[] GetDefaultInits()
	{
		return _defaultInitsCache.GetOrAdd(GetType(), static (type, self) =>
		{
			var metadata = DatamodelMetaRegistry.GetProps(type);
			List<DefaultInit> defaults = [];
			foreach (PropertyInfo prop in self.GetEditableProperties())
			{
				if (prop.GetCustomAttribute<DefaultValueAttribute>() is not { } attr) continue;
				object? value = ValidateValue(attr.DefaultValue, prop.PropertyType);
				// Keep reflection's null-to-default conversion and any non-generated properties.
				if (value != null && metadata.TryGetValue(prop.Name, out var entry) &&
					entry.Property.DeclaringType == prop.DeclaringType && entry.SetValue is { } set)
					defaults.Add(new(set, value));
				else
					defaults.Add(new(prop.SetValue, value));
			}
			return [.. defaults];
		}, this);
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
				defaults.SetValue(this, GetCopy(defaults.Value));
			}
			catch (Exception ex)
			{
				PT.PrintErr(ex);
			}
		}
	}

	internal static void DebugPrintLeftovers(bool p = false)
	{
		PT.Print("_netObjToProxy: ", _netObjToProxy.Count);
		PT.Print("_proxyToNetObj: ", _proxyToNetObj.Count);
		if (p)
		{
			foreach (var item in _netObjToProxy)
			{
				try
				{
					PT.Print(item.Key, ": ", item.Value);
				}
				catch { }
			}
		}
	}

	// Reading a lazy signal property during cleanup would construct the signal just to destroy it.
	internal virtual void DisconnectSignals()
	{
		_propertyChanged?.DisconnectAll(false);
		_renamed?.DisconnectAll();
		_treeEntered?.DisconnectAll();
		_treeExited?.DisconnectAll();
		_destroying?.DisconnectAll();
	}

	private void CleanupProperties()
	{
		(PropertyInfo[] signals, PropertyInfo[] refs) = _cleanupPropertiesCache.GetOrAdd(GetType(), static (_, self) =>
		{
			PropertyInfo[] props = [.. self.GetScriptProperties().Where(p => !p.IsDefined(typeof(IgnoreCleanupAttribute)))];
			return ([.. props.Where(p => p.PropertyType.IsAssignableTo(typeof(PTSignal)))],
				[.. props.Where(p => !p.PropertyType.IsAssignableTo(typeof(PTSignal)) &&
					(p.PropertyType.IsAssignableTo(typeof(NetworkedObject)) || p.PropertyType.IsAssignableTo(typeof(RefCounted))))]);
		}, this);

		DisconnectSignals();

		foreach (PropertyInfo propInfo in signals)
		{
			// Disconnect all signals
			object? val = propInfo.GetValue(this);
			if (val is PTSignal signal)
			{
				signal.DisconnectAll(propInfo.PropertyType == typeof(PTSignal));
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
				item.InvokeEnterTree(false);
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
					item.InvokeExitTree();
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

		Root?.Network?.ReplicateSync.CountInstanceLoaded(this);

		if (IsPropReady) return;
		IsPropReady = true;

		// Send replication when ready
		if (Root != null)
		{
			if (Root.Network != null)
			{
				if (Root.Network.IsServer && AutoReplicate)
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
		List<Node> nodes = [];
		CollectNodes(innerNode, nodes);
		return nodes.ToArray();

		static void CollectNodes(Node parent, List<Node> nodes)
		{
			int count = parent.GetChildCount(true);
			for (int i = 0; i < count; i++)
			{
				Node child = parent.GetChild(i, true);
				nodes.Add(child);
				CollectNodes(child, nodes);
			}
		}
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

	protected virtual void OnPropertyChanged([CallerMemberName] string propertyName = "", bool syncToNet = true)
	{
		_propertyChanged?.InvokeOne(propertyName);
		if (syncToNet)
			SyncPropToClients(propertyName);
	}

	protected void SyncPropToClients(string propertyName)
	{
		// If network has not started yet, return
		if (Root == null || Root.Network == null) return;

		// If root is not ready, return
		if (!Root.IsLoaded) return;

		// If during replication process, return
		if (!_isReplicating) return;

		PropSyncProp? entry = PropSyncRegistry.GetProp(GetType(), propertyName);

		if (entry == null) return;

		object? current = entry.GetValue(this);

		if (!ShouldBroadcastPropChange(propertyName, entry.HasSyncVar, entry.AllowAuthorWrite, entry.ServerOnly, entry.Unreliable, current, out bool broadcastUnreliable))
			return;

		if (Root.Network.IsServer)
			Root.Network.PropSync.BroadcastPropUpdate(this, entry, current, broadcastUnreliable);
		else
			Root.Network.PropSync.BroadcastPropUpdateToServer(this, entry, current, broadcastUnreliable);
	}

	private bool ShouldBroadcastPropChange(string propertyName, bool hasSyncVar, bool allowAuthorWrite, bool serverOnly, bool unreliableFlag,
		object? current, out bool broadcastUnreliable)
	{
		bool shouldBroadcast =
			!hasSyncVar
			|| (!allowAuthorWrite && !serverOnly)
			|| (allowAuthorWrite && NetworkAuthority == Root.Network.LocalPeerID)
			|| (serverOnly && Root.Network.IsServer)
			|| Root.Network.IsServer;

		broadcastUnreliable = unreliableFlag && !Root.Network.IsServer;

		if (!broadcastUnreliable && _lastSyncedValues?.TryGetValue(propertyName, out object? lastValue) == true)
		{
			if ((lastValue == null && current == null) || (lastValue != null && lastValue.Equals(current))) { return false; }
		}

		(_lastSyncedValues ??= [])[propertyName] = current;

		if (!shouldBroadcast) return false;

		if (broadcastUnreliable && !Root.Network.IsServer)
		{
			double currentTime = Time.GetTicksMsec() / 1000.0;

			if (_lastUnreliableSyncTime?.TryGetValue(propertyName, out double lastSyncTime) == true)
			{
				double elapsed = currentTime - lastSyncTime;

				if (elapsed < DefaultUnreliableSyncInterval)
				{
					return false;
				}
			}

			(_lastUnreliableSyncTime ??= [])[propertyName] = currentTime;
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

	public NetReplicateData GetNetReplicateData()
	{
		return GetNetReplicateData(NetworkParent?.NetworkPath ?? "");
	}

	internal NetReplicateData GetNetReplicateData(string parentPath)
	{
		_sequence++;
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

	internal NetworkedObject[] GetNetworkDescendants() => GetNetworkDescendants(replicating: false);

	internal NetworkedObject[] GetReplicateDescendants() => GetNetworkDescendants(replicating: true);

	[ThreadStatic] private static List<NetworkedObject>? _networkSnapshot;

	private NetworkedObject[] GetNetworkDescendants(bool replicating)
	{
		int count = ChildCount;
		if (count == 0 || (replicating && !ShouldReplicateChild)) return [];
		// No user code runs while traversing. Return a private snapshot, and release all
		// references in the thread-local scratch list before the caller handles it.
		List<NetworkedObject> snapshot = _networkSnapshot ??= new(count);
		try
		{
			AddNetworkDescendants(snapshot, replicating);
			return snapshot.ToArray();
		}
		finally
		{
			snapshot.Clear();
		}
	}

	private void AddNetworkDescendants(List<NetworkedObject> snapshot, bool replicating)
	{
		if (_nonInstanceChildren != null) snapshot.AddRange(_nonInstanceChildren);
		if (this is not Instance instance) return;
		foreach (Instance child in instance.Children)
		{
			snapshot.Add(child);
			if ((child.Children.Count != 0 || child._nonInstanceChildren is { Count: > 0 }) &&
				(!replicating || child.ShouldReplicateChild))
				child.AddNetworkDescendants(snapshot, replicating);
		}
	}

	private int ChildCount => (this is Instance i ? i.Children.Count : 0) + (_nonInstanceChildren?.Count ?? 0);

	internal NetworkedObject[] GetNetworkedChildren()
	{
		int count = ChildCount;
		if (count == 0) return [];

		NetworkedObject[] children = new NetworkedObject[count];
		if (this is Instance instance)
		{
			int index = 0;
			foreach (Instance child in instance.Children) children[index++] = child;
		}
		if (_nonInstanceChildren != null) _nonInstanceChildren.CopyTo(children, count - _nonInstanceChildren.Count);
		return children;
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
		var entries = PropSyncRegistry.GetIndexedProps(GetType());
		if (props.Length != 0 && Root?.Network?.IsServer == true)
			(_lastSyncedValues ??= []).EnsureCapacity(Math.Min(props.Length, entries.Length));

		foreach (NetPropReplicateData prop in props)
		{
			try
			{
				if (prop.Index < entries.Length)
					RecvPropUpdate(entries[prop.Index], prop.ValueRaw, prop.Sequence);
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

		NetPropReplicateData[] data = new NetPropReplicateData[entries.Count];
		int count = 0;
		foreach (PropSyncProp entry in entries.Values)
		{
			byte[] raw;
			if (entry.SerializeCurrent is { } serializeCurrent)
			{
				raw = serializeCurrent(this);
			}
			else
			{
				object? value = entry.GetValue(this);
				if (value is NetworkedObject obj) value = obj.GetObjectRef();
				if (value == null) continue;
				raw = entry.Serialize(value);
			}

			data[count++] = new NetPropReplicateData
			{
				Index = (ushort)entry.Index,
				ValueRaw = raw,
				Sequence = GetSequenceForProp(entry)
			};
		}

		return count == data.Length ? data : data[..count];
	}

	public NetPropNetworkedObjectRef? GetObjectRef()
	{
		return new()
		{ NetID = NetworkedObjectID };
	}

	internal void RecvPropUpdate(int propIndex, byte[] propValueRaw, long sequence)
	{
		if (PropSyncRegistry.GetProp(GetType(), propIndex) is { } entry)
			RecvPropUpdate(entry, propValueRaw, sequence);
	}

	internal void RecvPropUpdate(PropSyncProp entry, byte[] propValueRaw, long sequence)
	{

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

			if (deserialized is NetPropNetworkedObjectRef nref && nref.NetID != null)
			{
				NetworkedObject? refObj = Root.GetNetObjectFromID(nref.NetID);
				if (refObj == null)
				{
					PendingProps.Add(entry.Name);
					NetPropNetworkedObjectRef newRef = nref;
					newRef.TargetProp = entry;
					if (!Root.Network.PropSync.PendingRefs.TryGetValue(nref.NetID, out var refs))
					{
						refs = [];
						Root.Network.PropSync.PendingRefs[nref.NetID] = refs;
					}
					refs.Add((newRef, this));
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

	private void SetPropNoReplicate(PropSyncProp prop, object? value)
	{
		_isReplicating = false;
		try
		{
			if (Root.Network.IsServer || NetworkPropSync.CheckPropHasAuthority(prop, this, Root.Network.LocalPeerID))
				(_lastSyncedValues ??= [])[prop.Name] = value;
			else
				_lastSyncedValues?.Remove(prop.Name);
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

		netObj.Name = className;
		return netObj;
	}

	[ScriptMethod]
	public NetworkedObject Clone(NetworkedObject? parent = null)
	{
		return CloneInternal(parent, true);
	}

	internal NetworkedObject CloneInternal(NetworkedObject? parent = null, bool isRoot = false)
	{
		NetworkedObject clonedRoot = NewInternal(ClassName, null, Root)!;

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
				item.CloneInternal(clonedRoot);
			}
		}

		// Don't call init overrides, copy properties will overrides
		clonedRoot.CallInitOverrides = false;

		CopyProperties(this, clonedRoot);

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

		if (callReady)
		{
			// All properties are ready
			clonedRoot.InvokePropReady();
		}

		return clonedRoot;
	}

	public static void CopyProperties(NetworkedObject from, NetworkedObject to)
	{
		to.Root = from.Root;

		foreach (DatamodelMetaProp prop in DatamodelMetaRegistry.GetCloneProperties(from.GetType()))
		{
			try
			{
				if (prop.CopyValue is { } copy)
				{
					copy(from, to);
					continue;
				}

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
		// If this is marked as no sync, use network path instead. as ID will not be available
		if (GetType().IsDefinedCached(typeof(NoSyncAttribute), true)) return NetworkPath;
		return string.IsNullOrEmpty(NetworkedObjectID) ? NetworkPath : "i:" + NetworkedObjectID;
	}

	public void RpcId(int id, string methodName, params object?[]? args) =>
		SendRpcToPeer(id, methodName, args, null);

	protected void RpcBinaryId(int id, string methodName, ReadOnlyMemory<byte> data) =>
		SendRpcToPeer(id, methodName, null, data);

	private void SendRpcToPeer(int id, string methodName, object?[]? args, ReadOnlyMemory<byte>? data)
	{
		RpcDispatchEntry entry = RpcDispatchRegistry.GetEntry(GetType(), methodName, out int methodId);

		if (Root == null || Root.Network == null || Root.Network.NetInstance == null)
		{
			entry.InvokeLocal(this, data.HasValue ? [data.Value.ToArray()] : args);
			return;
		}

		if (entry.CallLocal && id == Root.Network.LocalPeerID)
		{
			entry.InvokeLocal(this, data.HasValue ? [data.Value.ToArray()] : args);
		}

		if (id == 1 && Root.Network.IsServer) return;

		byte[] msg = data.HasValue
			? InternalNetMsg.SerializeBinary(ProcessRpcTarget(), methodId, data.Value)
			: BuildRpcPacket(methodId, false, args);

		if (Globals.UseLogRPC)
		{
			int count = data.HasValue ? 1 : args?.Length ?? 0;
			PT.Print($"RPCID {id} {methodName} ({msg.Length.Bytes().Kilobytes}kb) ({count} args)");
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
		if (GetType().IsDefinedCached(typeof(StaticAttribute), false) && !forceDestroy) throw new InvalidOperationException("Cannot destroy a static class");
		if (GetType().IsDefinedCached(typeof(InternalAttribute), false) && !forceDestroy) throw new InvalidOperationException("Cannot destroy an internal class");
		if (this is Player && !forceDestroy) throw new InvalidOperationException("Cannot destroy a player, use Kick instead.");
		if (IsDeleted) return;

		_destroying?.Invoke();

		NetworkedObject? parent = NetworkParent;

		if (parent != null && parent is Instance prei)
		{
			prei.ChildDeletingSignal?.InvokeOne(this);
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
			i.ChildDeletedSignal?.InvokeOne(this);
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
			_netObjToProxy.TryRemove(this, out _);
			_proxyToNetObj.TryRemove(GDNode, out _);
			GDNode.QueueFree();
		}
		GDNode = to;
		SlotNode = to;
		_netObjToProxy[this] = to;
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
			if (_processRegistered) return;
			Globals.GodotProcess += RunProcess;
			_processRegistered = true;
		}
		else
		{
			if (!_processRegistered) return;
			Globals.GodotProcess -= RunProcess;
			_processRegistered = false;
		}
	}

	public void SetPhysicsProcess(bool enabled)
	{
		if (IsDeleted) return;

		if (enabled)
		{
			if (_physicsProcessRegistered) return;
			Globals.GodotPhysicsProcess += RunPhysicsProcess;
			_physicsProcessRegistered = true;
		}
		else
		{
			if (!_physicsProcessRegistered) return;
			Globals.GodotPhysicsProcess -= RunPhysicsProcess;
			_physicsProcessRegistered = false;
		}
	}

	protected byte[] BuildRpcPacket(string methodName, params object?[] args)
	{
		return BuildRpcPacket(RpcDispatchRegistry.GetMethodId(GetType(), methodName), false, args);
	}

	// The memory formatter writes the same length and bytes as byte[]. Serialize the
	// populated portion of a reusable packet buffer before it is sent to the worker.
	protected byte[] BuildBinaryRpcPacket(string methodName, ReadOnlyMemory<byte> data)
	{
		int methodId = RpcDispatchRegistry.GetMethodId(GetType(), methodName);
		return InternalNetMsg.SerializeBinary(ProcessRpcTarget(), methodId, data);
	}

	private byte[] BuildRpcPacket(int methodId, bool broadcastAll, object?[]? args)
	{
		if (!broadcastAll && args is [byte[] bytes])
			return InternalNetMsg.SerializeBinary(ProcessRpcTarget(), methodId, bytes);

		byte[][] msg = args == null ? [] : new byte[args.Length][];

		for (int i = 0; i < msg.Length; i++)
		{
			msg[i] = NetworkPropSync.SerializePropValue(args![i]);
		}

		return SerializeRpcPacket(methodId, broadcastAll, msg);
	}

	private byte[] SerializeRpcPacket(int methodId, bool broadcastAll, byte[][] msg)
	{
		InternalNetMsg.InternalNetMsgPayload payload = new()
		{
			BroadcastAll = broadcastAll,
			Target = ProcessRpcTarget(),
			TargetMethod = methodId,
			ByteArrays = msg,
			OriginSender = 0,
		};

#if DEBUG
		if (Globals.UseNetTrace)
		{
			payload.StackTrace = System.Environment.StackTrace;
		}
#endif

		return SerializeUtils.Serialize(payload);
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

	public override bool Equals(object? obj) =>
		obj is NetworkedObject netobj &&
		ExistInNetwork == netobj.ExistInNetwork &&
		(ExistInNetwork ? NetworkedObjectID == netobj.NetworkedObjectID : ObjectID == netobj.ObjectID);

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
