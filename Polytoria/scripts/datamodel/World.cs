// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Client;
#if CREATOR
using Polytoria.Creator;
using Polytoria.Datamodel.Creator;
using Polytoria.Creator.UI;
#endif
using Polytoria.Datamodel.Services;
using Polytoria.Schemas.API;
using Polytoria.Scripting;
using Polytoria.Shared;
using Polytoria.Utils;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using Polytoria.Networking;
using Polytoria.Shared.AssetLoaders;
using System.Collections.Concurrent;

namespace Polytoria.Datamodel;

[Static("world")]
public sealed partial class World : Instance
{
	private const double ClockSyncFastInterval = 0.25;
	private const double ClockSyncInterval = 1.0;
	private const int ClockSyncFastCount = 8;
	private const int ClockSampleCount = 16;
	private const double ClockSlewRate = 0.05;
	private const double ClockSnapThreshold = 0.25;
	private const double VitalInterval = 3.0;

	private double _vitalTimer = 0;

	private static ulong _clockFrame = ulong.MaxValue;
	private static double _clock;
	private static double _previousClock;
	private static ulong _physicsClockFrame;
	private static double _physicsClock;

	private double _clockOffset;
	private double _clockOffsetTarget;
	private bool _clockSynced;
	private int _clockSyncCount;
	private double _lastSyncRequest = 0;
	private readonly List<(double Delay, double Offset)> _clockSamples = [];
	private readonly HashSet<Dynamic> _interpolating = [];
	internal IReadOnlySet<Dynamic> Interpolating => _interpolating;
	private readonly List<Dynamic> _interpolationDone = [];
	private int _interpolateStart;
	private readonly Dictionary<int, NetTimeline> _netTimelines = [];
	private readonly HashSet<int> _removedTimelinePeers = [];
	private uint _nextId = 0;
	private long _vitalAssetMemory = 0;

	private bool _isLegacyWorld = false;

	private const int ServerHighLoadThreshold = 10;
	private static World? _current;
	private int _worldID = 0;
	private bool _serverUnderLoad = false;
	private readonly ConcurrentDictionary<string, List<TaskCompletionSource<NetworkedObject?>>> _pendingRequests = [];
	internal int PendingNetObjectsCount => _pendingRequests.Count;
	private readonly ConcurrentDictionary<string, List<TaskCompletionSource<NetworkedObject?>>> _pendingReadyRequests = [];

	internal int WorldSessionID = 0;

	public PTSignal Loaded { get; private set; } = new();

	[Attributes.Obsolete("Use 'Hooks.Updated' instead.")]
	[ScriptProperty]
	public PTSignal<double> Rendered { get; private set; } = new();

	[ScriptProperty]
	public bool IsLocalTest => _worldID == 0;

	public SessionTypeEnum SessionType { get; set; } = SessionTypeEnum.Client;

	[ScriptProperty, SyncVar]
	public bool IsLegacyWorld
	{
		get => _isLegacyWorld;
		internal set
		{
			_isLegacyWorld = value;
			OnPropertyChanged();
		}
	}

	[SyncVar]
	public long VitalAssetMemory
	{
		get => _vitalAssetMemory;
		set
		{
			_vitalAssetMemory = value;
			OnPropertyChanged();
		}
	}

	public bool IsLoaded { get; private set; }
	internal bool ClientScriptsDispatched { get; private set; }

	public event Action<Instance>? InstanceEnteredTree;
	public event Action<Instance>? InstanceExitingTree;
	public event Action? ClientScriptRunDispatch;
	internal event Action<APIPlaceInfo>? WorldInfoReady;
	internal event Action<APIPlaceMedia[]>? WorldMediaReady;

	public Environment Environment => GetService(ref field, "Environment");
	public Players Players => GetService(ref field, "Players");
	public Lighting Lighting => GetService(ref field, "Lighting");
	public PlayerDefaults PlayerDefaults => GetService(ref field, "PlayerDefaults");
	public ScriptService ScriptService => GetService(ref field, "ScriptService");
	public Hidden Hidden => GetService(ref field, "Hidden");
	public ServerHidden ServerHidden => GetService(ref field, "ServerHidden");
	public PlayerGUI PlayerGUI => GetService(ref field, "PlayerGUI");
	public ChatService Chat => GetService(ref field, "Chat");
	public InputService Input => GetService(ref field, "Input");
	public FilterService Filter => GetService(ref field, "Filter");
	public AssetsService Assets => GetService(ref field, "Assets");
	public AchievementsService Achievements => GetService(ref field, "Achievements");
	public CoreUIService CoreUI => GetService(ref field, "CoreUI");
	public Stats Stats => GetService(ref field, "Stats");
	public Teams Teams => GetService(ref field, "Teams");
	public DatastoreService Datastore => GetService(ref field, "Datastore");
	public HttpService Http => GetService(ref field, "Http");
	public InsertService Insert => GetService(ref field, "Insert");
	public PurchasesService Purchases => GetService(ref field, "Purchases");
	public TweenService Tween => GetService(ref field, "Tween");
	public CaptureService Capture => GetService(ref field, "Capture");
	public PresenceService Presence => GetService(ref field, "Presence");
	public PreferencesService Preferences => GetService(ref field, "Preferences");
	public IOService IO => GetService(ref field, "IO");
	public WorldsService Worlds => GetService(ref field, "Worlds");
	public SocialService Social => GetService(ref field, "Social");
	public HookService Hooks => GetService(ref field, "Hooks");
#if CREATOR
	public CreatorContextService CreatorContext => GetService(ref field, "CreatorContext");
#endif
	public Temporary TemporaryContainer => GetService(ref field, "Temporary");

	/// <summary>
	/// Keeps the last result, it is looked up again when it was renamed, moved or deleted
	/// </summary>
	private T GetService<T>(ref T? service, string name) where T : Instance
	{
		if (service == null || service.IsDeleted || service.NetworkParent != this || service.Name != name)
		{
			service = FindChild<T>(name);
		}

		return service!;
	}

	internal NetworkService Network { get; set; } = null!;
	internal DatamodelBridge Bridge { get; set; } = null!;

	internal World3D World3D { get; set; } = null!;
#if CREATOR
	internal WorldContainer? Container { get; set; } = null!;

	internal CreatorSession LinkedSession = null!;
	internal string? WorldFilePath;
#endif
	internal Viewport? RootViewport { get; set; }
	internal ClientEntry? Entry { get; set; }

	public static World? Current
	{
		get => _current;
		set
		{
			_current = value;

#if CREATOR
			Menu.Singleton?.SwitchTo(value);
			Explorer.Singleton?.SwitchTo(value);
			Properties.Singleton?.SwitchTo(value);
			FileBrowser.Singleton?.SwitchTo(value?.LinkedSession);

			// Set window title
			if (value != null && value.LinkedSession != null)
			{
				DisplayServer.WindowSetTitle($"{value.LinkedSession.Metadata.ProjectName} - Polytoria Creator v{Globals.AppVersion}");
				CreatorService.CurrentSession = value.LinkedSession;
			}
#endif
		}
	}

	public readonly ConcurrentDictionary<string, NetworkedObject> NetworkObjects = [];
	public readonly ConcurrentDictionary<string, NetworkedObject> Objects = [];

	[ScriptProperty, ScriptLegacyProperty("GameID")]
	public int WorldID
	{
		get => _worldID;
		internal set
		{
			_worldID = value;
			if (_worldID != 0)
			{
				FetchWorldInfo();
				FetchWorldMedia();
			}
		}
	}

	[ScriptProperty]
	public int ServerID { get; internal set; }

	[ScriptProperty]
	public decimal UpTime { get; private set; } = 0;

	[ScriptProperty]
	public decimal ServerTime => (decimal)NetTime;

	internal static double LocalClock
	{
		get
		{
			ulong frame = Engine.GetProcessFrames();
			if (frame != _clockFrame)
			{
				_clockFrame = frame;
				_previousClock = _clock;
				_clock = Time.GetTicksUsec() / 1e6;
			}
			return _clock;
		}
	}

	internal static double PhysicsClock
	{
		get
		{
			ulong frame = Engine.GetPhysicsFrames();
			if (frame != _physicsClockFrame)
			{
				double now = Time.GetTicksUsec() / 1e6;
				double step = 1.0 / Engine.PhysicsTicksPerSecond;
				double next = _physicsClock + (frame - _physicsClockFrame) * step;
				_physicsClock = _physicsClockFrame == 0 || next < now - 0.1 ? now : Mathf.Min(next, now);
				_physicsClockFrame = frame;
			}
			return _physicsClock;
		}
	}

	internal static double LocalFrameTime => LocalClock - _previousClock;

	internal double NetTime => LocalClock + _clockOffset;

	internal double NetTimeNow => Time.GetTicksUsec() / 1e6 + _clockOffset;

	internal double NetReceiveTime => (Network?.NetInstance?.LastReceiveTime ?? LocalClock) + _clockOffset;

	internal int SnapshotThrottle { get; set; } = 1;

	internal double PhysicsNetTime => PhysicsClock + _clockOffset;

	internal double ClockSnapTotal { get; private set; }

	internal bool IsClockSynced => _clockSynced || Network == null || Network.IsServer;

	internal void AddInterpolating(Dynamic dyn)
	{
		_interpolating.Add(dyn);
	}

	internal NetTimeline GetNetTimeline(int peerID)
	{
		if (!_netTimelines.TryGetValue(peerID, out NetTimeline? timeline))
		{
			if (_removedTimelinePeers.Contains(peerID)) return GetNetTimeline(1);
			timeline = new(this);
			_netTimelines[peerID] = timeline;
		}
		return timeline;
	}

	internal void RemoveNetTimeline(int peerID)
	{
		_netTimelines.Remove(peerID);
		_removedTimelinePeers.Add(peerID);
	}

	[ScriptProperty, Attributes.Obsolete("Use Players.PlayersCount instead")]
	public int PlayersConnected => Players.PlayersCount;

	[ScriptProperty]
	public int InstanceCount { get; private set; } = 0;

	[ScriptProperty, Attributes.Obsolete("Use InstanceCount instead")]
	public int LocalInstanceCount => InstanceCount;

	[ScriptMethod]
	public async Task<NetworkedObject?> GetNetworkedObject(string networkID)
	{
		return await WaitForNetObjectAsync(networkID);
	}

	[ScriptMethod]
	public double GetFPS()
	{
		return Engine.GetFramesPerSecond();
	}

	[SyncVar]
	public bool ServerUnderLoad
	{
		get => _serverUnderLoad;
		set
		{
			if (_serverUnderLoad != value)
			{
				_serverUnderLoad = value;
				OnPropertyChanged();
			}
		}
	}

	internal APIPlaceInfo? WorldInfo { get; private set; }
	internal APIPlaceMedia[]? WorldMedia { get; private set; }
	internal int FirstWorldMedia = 0;

	public override void Init()
	{
		base.Init();
		SetProcess(true);
		_clockOffset = -LocalClock;
#if CREATOR
		Properties.Singleton?.Insert(this);
#endif
		if (SessionType == SessionTypeEnum.Client)
		{
			RegisterNewNetworkedObject(this, "1");
		}
	}

	public override void PreDelete()
	{
		NetworkObjects.Clear();
		Objects.Clear();
		_pendingReadyRequests.Clear();
		_pendingRequests.Clear();
		_interpolating.Clear();
		base.PreDelete();
	}

	public override void Process(double delta)
	{
		UpTime += (decimal)delta;
		Rendered.Invoke(delta);

		// Clock sync
		if (Network != null)
		{
			if (Network.IsServer)
			{
				_vitalTimer += delta;

				if (_vitalTimer > VitalInterval)
				{
					_vitalTimer = 0;
					SyncVitals();
				}
			}
			else if (SessionType == SessionTypeEnum.Client && Network.NetInstance != null)
			{
				double currentTime = Time.GetTicksUsec() / 1e6;
				if (currentTime - _lastSyncRequest >= (_clockSyncCount < ClockSyncFastCount ? ClockSyncFastInterval : ClockSyncInterval))
				{
					_lastSyncRequest = currentTime;
					_clockSyncCount++;
					RpcId(1, nameof(NetRecvClockSyncRequest), currentTime);
				}

				if (_clockSynced)
				{
					double diff = _clockOffsetTarget - _clockOffset;
					if (Mathf.Abs(diff) > ClockSnapThreshold)
					{
						_clockOffset += diff;
						ClockSnapTotal += diff;
					}
					else
					{
						double step = delta * ClockSlewRate;
						_clockOffset += Mathf.Clamp(diff, -step, step);
					}
				}
			}
		}

		int start = _interpolateStart < _interpolating.Count ? _interpolateStart : 0;
		_interpolateStart = 0;
		int index = 0;
		foreach (Dynamic dyn in _interpolating)
		{
			if (index >= start) TickInterpolation(dyn, delta, index);
			index++;
		}
		index = 0;
		foreach (Dynamic dyn in _interpolating)
		{
			if (index >= start) break;
			TickInterpolation(dyn, delta, index);
			index++;
		}
		if (_interpolationDone.Count > 0)
		{
			_interpolating.ExceptWith(_interpolationDone);
			_interpolationDone.Clear();
		}
		base.Process(delta);
	}

	private void TickInterpolation(Dynamic dyn, double delta, int index)
	{
		bool hadBudget = !NetMotion.CastBudgetSpent;
		if (dyn.IsDeleted || !dyn.UpdateTransformTick(delta))
		{
			_interpolationDone.Add(dyn);
		}
		if (hadBudget && NetMotion.CastBudgetSpent) _interpolateStart = index;
	}

	// update server vital signs
	private void SyncVitals()
	{
		VitalAssetMemory = AssetLoader.Singleton.AssetSizeBytes;

		// Check if under load
		ServerUnderLoad = Engine.GetFramesPerSecond() <= ServerHighLoadThreshold;
	}

	#region Clock Sync

	[NetRpc(AuthorityMode.Any, TransferMode = TransferMode.Unreliable)]
	private void NetRecvClockSyncRequest(double clientSendTime)
	{
		double serverReceiveTime = Network.NetInstance!.LastReceiveTime + _clockOffset;
		RpcId(RemoteSenderId, nameof(NetRecvSyncResponse), clientSendTime, serverReceiveTime, Time.GetTicksUsec() / 1e6 + _clockOffset);
	}

	[NetRpc(AuthorityMode.Authority, TransferMode = TransferMode.Unreliable)]
	private void NetRecvSyncResponse(double clientSendTime, double serverReceiveTime, double serverSendTime)
	{
		double clientReceiveTime = Network.NetInstance!.LastReceiveTime;
		double delay = clientReceiveTime - clientSendTime - (serverSendTime - serverReceiveTime);
		if (delay < 0) return;

		_clockSamples.Add((delay, (serverReceiveTime - clientSendTime + serverSendTime - clientReceiveTime) / 2));
		if (_clockSamples.Count > ClockSampleCount)
		{
			_clockSamples.RemoveAt(0);
		}

		_clockOffsetTarget = _clockSamples.MinBy(s => s.Delay).Offset;

		if (!_clockSynced)
		{
			_clockOffset = _clockOffsetTarget;
			_clockSynced = true;
		}
	}

	#endregion

	public void ListenToNetworkService()
	{
		// Fire ready for client/server
		if (Network != null)
		{
			Network.ClientReady += InvokeReady;
			Network.ServerStarted += InvokeReady;
		}
	}

	internal void ReportNetworkObjectEnterTree(NetworkedObject netObj)
	{
		if (netObj is Instance instance)
		{
			InstanceEnteredTree?.Invoke(instance);
			instance.CountedInTree = true;
			InstanceCount++;
		}
	}

	internal void ReportNetworkObjectExitTree(NetworkedObject netObj)
	{
		if (netObj is Instance instance)
		{
			InstanceExitingTree?.Invoke(instance);

			// Instances that never became ready were not counted
			if (!instance.CountedInTree) return;
			instance.CountedInTree = false;
			InstanceCount--;
		}
	}

	public NetworkedObject? GetNetObjectFromID(string networkID)
	{
		return NetworkObjects.TryGetValue(networkID, out NetworkedObject? netObj) ? netObj : null;
	}

	public NetworkedObject? GetObjectFromID(string objID)
	{
		return Objects.TryGetValue(objID, out NetworkedObject? netObj) ? netObj : null;
	}

	/// <summary>
	/// Wait for net object, this will also ensure that it's ready
	/// </summary>
	/// <param name="networkID"></param>
	/// <param name="timeoutMs"></param>
	/// <returns></returns>
	public async Task<NetworkedObject?> WaitForNetObjectAsync(string networkID, int timeoutMs = 5000)
	{
		NetworkedObject? obj = await WaitForNetObjectExistAsync(networkID, timeoutMs);
		if (obj != null)
		{
			await WaitForNetObjectReadyAsync(networkID, timeoutMs);
			return obj;
		}
		else
		{
			return null;
		}
	}

	private async Task<NetworkedObject?> WaitForNetObjectExistAsync(string networkID, int timeoutMs = 5000)
	{
		if (NetworkObjects.TryGetValue(networkID, out NetworkedObject? netObj))
			return netObj;

		return await WaitPending(_pendingRequests, networkID, timeoutMs);
	}

	private async Task<NetworkedObject?> WaitForNetObjectReadyAsync(string networkID, int timeoutMs = 5000)
	{
		// Try to get the object first
		if (!NetworkObjects.TryGetValue(networkID, out NetworkedObject? netObj))
			return null;

		if (netObj.IsPropReady)
			return netObj;

		return await WaitPending(_pendingReadyRequests, networkID, timeoutMs);
	}

	private static async Task<NetworkedObject?> WaitPending(ConcurrentDictionary<string, List<TaskCompletionSource<NetworkedObject?>>> pending,
		string networkID, int timeoutMs)
	{
		TaskCompletionSource<NetworkedObject?> tcs = new();
		List<TaskCompletionSource<NetworkedObject?>> waiters = pending.GetOrAdd(networkID, _ => []);
		lock (waiters) waiters.Add(tcs);

		using CancellationTokenSource timeout = new();
		await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs, timeout.Token));
		timeout.Cancel();

		lock (waiters)
		{
			waiters.Remove(tcs);
			if (waiters.Count == 0) pending.TryRemove(KeyValuePair.Create(networkID, waiters));
		}
		return tcs.Task.IsCompleted ? tcs.Task.Result : null;
	}

	private static void CompletePending(ConcurrentDictionary<string, List<TaskCompletionSource<NetworkedObject?>>> pending, NetworkedObject netObj)
	{
		if (!pending.TryRemove(netObj.NetworkedObjectID, out List<TaskCompletionSource<NetworkedObject?>>? waiters)) return;

		TaskCompletionSource<NetworkedObject?>[] toComplete;
		lock (waiters) toComplete = [.. waiters];
		foreach (TaskCompletionSource<NetworkedObject?> tcs in toComplete) tcs.TrySetResult(netObj);
	}


	internal void RegisterNewNetworkedObject(NetworkedObject netObj, string? forceId = null)
	{
		if (netObj.NetworkedObjectID == "")
		{
			_nextId++;
			string targetId = WorldSessionID + (forceId ?? _nextId.ToString());
			netObj.NetworkedObjectID = targetId;
		}
	}

	internal void RegisterNetworkedObject(NetworkedObject netObj)
	{
		NetworkObjects[netObj.NetworkedObjectID] = netObj;
		CompletePending(_pendingRequests, netObj);
	}

	internal void UnregisterNetworkedObject(NetworkedObject netObj)
	{
		NetworkObjects.TryRemove(netObj.NetworkedObjectID, out _);
	}

	internal void RegisterObject(NetworkedObject netObj)
	{
		Objects[netObj.ObjectID] = netObj;
	}

	internal void UnregisterObject(NetworkedObject netObj)
	{
		Objects.TryRemove(netObj.ObjectID, out _);
	}

	internal void ReportNetworkedObjectReady(NetworkedObject netObj)
	{
		CompletePending(_pendingReadyRequests, netObj);
	}

	internal void InvokeReady()
	{
		if (IsLoaded) return;
		Callable.From(() =>
		{
			if (IsLoaded) return;
			IsLoaded = true;
			Loaded?.Invoke();
		}).CallDeferred();
	}

	private async void FetchWorldInfo()
	{
		try
		{
			APIPlaceInfo info = await PolyAPI.WithRetry(this, () => PolyAPI.GetWorldFromID(WorldID));
			if (IsDeleted) return;
			WorldInfo = info;

			// Set Window title to game name
			DisplayServer.WindowSetTitle($"{TitleEllipsis(info.Name, 50)} - Polytoria v{Globals.AppVersion}");

			WorldInfoReady?.Invoke(info);
		}
		catch (Exception ex)
		{
			if (!IsDeleted) PT.PrintErrV("Failed to fetch world info: ", ex);
		}
	}

	private async void FetchWorldMedia()
	{
		try
		{
			APIPlaceMedia[]? media = await PolyAPI.WithRetry(this, () => PolyAPI.GetWorldMedia(WorldID));
			if (IsDeleted) return;
			WorldMedia = media;

			if (media != null && media.Length != 0)
			{
				FirstWorldMedia = media[0].Id;
				WorldMediaReady?.Invoke(media);
			}
		}
		catch (Exception ex)
		{
			if (!IsDeleted) PT.PrintErrV("Failed to fetch world media: ", ex);
		}
	}

	private static string TitleEllipsis(string text, int maxLength) =>
	text.Length > maxLength ? string.Concat(text.AsSpan(0, maxLength), "...") : text;


	internal void DispatchClientScriptRun()
	{
		PT.Print("Dispatch Client run");
		ClientScriptsDispatched = true;
		ClientScriptRunDispatch?.Invoke();
	}

	/// <summary>
	/// Setup full game hierarchy
	/// </summary>
	/// <returns></returns>
	public World Setup()
	{
		InputService? inputService = FindChild<InputService>("Input");

		if (inputService == null)
		{
			inputService = Globals.LoadInstance<InputService>(Root);
			inputService.NameOverride = "Input";
			inputService.NetworkParent = this;
		}

		AssetsService? assetsService = FindChild<AssetsService>("Assets");

		if (assetsService == null)
		{
			assetsService = Globals.LoadInstance<AssetsService>(Root);
			assetsService.NameOverride = "Assets";
			assetsService.NetworkParent = this;
		}

		Temporary? temporary = FindChild<Temporary>("Temporary");

		if (temporary == null)
		{
			temporary = Globals.LoadInstance<Temporary>(Root);
			temporary.NameOverride = "Temporary";
			temporary.NetworkParent = this;
		}

		// Root classes
		Environment? environment = FindChild<Environment>("Environment");

		if (environment == null)
		{
			environment = Globals.LoadInstance<Environment>(Root);
			environment.NetworkParent = this;
		}

		Lighting? lighting = FindChild<Lighting>("Lighting");

		if (lighting == null)
		{
			lighting = Globals.LoadInstance<Lighting>(Root);
			lighting.NetworkParent = this;
		}

		Players? players = FindChild<Players>("Players");

		if (players == null)
		{
			players = Globals.LoadInstance<Players>(Root);
			players.NetworkParent = this;
		}

		ScriptService? scriptService = FindChild<ScriptService>("ScriptService");

		if (scriptService == null)
		{
			scriptService = Globals.LoadInstance<ScriptService>(Root);
			scriptService.NetworkParent = this;
		}

		Hidden? hidden = FindChild<Hidden>("Hidden");

		if (hidden == null)
		{
			hidden = Globals.LoadInstance<Hidden>(Root);
			hidden.NetworkParent = this;
		}

		ServerHidden? serverHidden = FindChild<ServerHidden>("ServerHidden");

		if (serverHidden == null)
		{
			serverHidden = Globals.LoadInstance<ServerHidden>(Root);
			serverHidden.NetworkParent = this;
		}

		PlayerDefaults? playerDefaults = FindChild<PlayerDefaults>("PlayerDefaults");

		if (playerDefaults == null)
		{
			playerDefaults = Globals.LoadInstance<PlayerDefaults>(Root);
			playerDefaults.NetworkParent = this;
		}

		PlayerGUI? playerGUI = FindChild<PlayerGUI>("PlayerGUI");

		if (playerGUI == null)
		{
			playerGUI = Globals.LoadInstance<PlayerGUI>(Root);
			playerGUI.NetworkParent = this;
		}

		ChatService? chatService = FindChild<ChatService>("Chat");

		if (chatService == null)
		{
			chatService = Globals.LoadInstance<ChatService>(Root);
			chatService.NameOverride = "Chat";
			chatService.NetworkParent = this;
		}

		FilterService? filterService = FindChild<FilterService>("Filter");

		if (filterService == null)
		{
			filterService = Globals.LoadInstance<FilterService>(Root);
			filterService.NameOverride = "Filter";
			filterService.NetworkParent = this;
		}

#if CREATOR
		if (SessionType == SessionTypeEnum.Creator)
		{
			CreatorContextService? creatorContext = FindChild<CreatorContextService>("CreatorContext");
			if (creatorContext == null)
			{
				creatorContext = Globals.LoadInstance<CreatorContextService>(Root);
				creatorContext.NetworkParent = this;
			}
		}
#endif

		AchievementsService? achievementsService = FindChild<AchievementsService>("Achievements");
		if (achievementsService == null)
		{
			achievementsService = Globals.LoadInstance<AchievementsService>(Root);
			achievementsService.NameOverride = "Achievements";
			achievementsService.NetworkParent = this;
		}

		CoreUIService? coreUIService = FindChild<CoreUIService>("CoreUI");
		if (coreUIService == null)
		{
			coreUIService = Globals.LoadInstance<CoreUIService>(Root);
			coreUIService.NameOverride = "CoreUI";
			coreUIService.NetworkParent = this;
		}

		Stats? stats = FindChild<Stats>("Stats");
		if (stats == null)
		{
			stats = Globals.LoadInstance<Stats>(Root);
			stats.NameOverride = "Stats";
			stats.NetworkParent = this;
		}

		Teams? teams = FindChild<Teams>("Teams");
		if (teams == null)
		{
			teams = Globals.LoadInstance<Teams>(Root);
			teams.NameOverride = "Teams";
			teams.NetworkParent = this;
		}

		DatastoreService? datastoreService = FindChild<DatastoreService>("Datastore");
		if (datastoreService == null)
		{
			datastoreService = Globals.LoadInstance<DatastoreService>(Root);
			datastoreService.NameOverride = "Datastore";
			datastoreService.NetworkParent = this;
		}

		HttpService? httpService = FindChild<HttpService>("Http");
		if (httpService == null)
		{
			httpService = Globals.LoadInstance<HttpService>(Root);
			httpService.NameOverride = "Http";
			httpService.NetworkParent = this;
		}

		InsertService? insertService = FindChild<InsertService>("Insert");
		if (insertService == null)
		{
			insertService = Globals.LoadInstance<InsertService>(Root);
			insertService.NameOverride = "Insert";
			insertService.NetworkParent = this;
		}

		PurchasesService? purchasesService = FindChild<PurchasesService>("Purchases");
		if (purchasesService == null)
		{
			purchasesService = Globals.LoadInstance<PurchasesService>(Root);
			purchasesService.NameOverride = "Purchases";
			purchasesService.NetworkParent = this;
		}

		TweenService? tweenService = FindChild<TweenService>("Tween");
		if (tweenService == null)
		{
			tweenService = Globals.LoadInstance<TweenService>(Root);
			tweenService.NameOverride = "Tween";
			tweenService.NetworkParent = this;
		}

		HookService? hookService = FindChild<HookService>("Hooks");
		if (hookService == null)
		{
			hookService = Globals.LoadInstance<HookService>(Root);
			hookService.NameOverride = "Hooks";
			hookService.NetworkParent = this;
		}

		CaptureService? captureService = FindChild<CaptureService>("Capture");
		if (captureService == null)
		{
			captureService = Globals.LoadInstance<CaptureService>(Root);
			captureService.NameOverride = "Capture";
			captureService.NetworkParent = this;
		}

		PresenceService? presenceService = FindChild<PresenceService>("Presence");
		if (presenceService == null)
		{
			presenceService = Globals.LoadInstance<PresenceService>(Root);
			presenceService.NameOverride = "Presence";
			presenceService.NetworkParent = this;
		}

		PreferencesService? preferencesService = FindChild<PreferencesService>("Preferences");
		if (preferencesService == null)
		{
			preferencesService = Globals.LoadInstance<PreferencesService>(Root);
			preferencesService.NameOverride = "Preferences";
			preferencesService.NetworkParent = this;
		}

		IOService? ioService = FindChild<IOService>("IO");
		if (ioService == null)
		{
			ioService = Globals.LoadInstance<IOService>(Root);
			ioService.NameOverride = "IO";
			ioService.NetworkParent = this;
		}

		WorldsService? worldsService = FindChild<WorldsService>("Worlds");
		if (worldsService == null)
		{
			worldsService = Globals.LoadInstance<WorldsService>(Root);
			worldsService.NameOverride = "Worlds";
			worldsService.NetworkParent = this;
		}

		SocialService? socialService = FindChild<SocialService>("Social");
		if (socialService == null)
		{
			socialService = Globals.LoadInstance<SocialService>(Root);
			socialService.NameOverride = "Social";
			socialService.NetworkParent = this;
		}

		// Sub childrens
		Camera? camera = Environment.FindChild<Camera>("Camera");

		if (camera == null)
		{
			camera = Globals.LoadInstance<Camera>(Root);
			camera.NetworkParent = Environment;
		}

		SunLight? sunLight = Lighting.FindChild<SunLight>("SunLight");

		if (sunLight == null)
		{
			sunLight = Globals.LoadInstance<SunLight>(Root);
			sunLight.NetworkParent = Lighting;
		}

		Inventory? inventory = playerDefaults.FindChild<Inventory>("Inventory");

		if (inventory == null)
		{
			inventory = Globals.LoadInstance<Inventory>(Root);
			inventory.NetworkParent = playerDefaults;
		}

		// Sort childrens
		List<Instance> orderedChildren =
		[
			environment,
			lighting,
			players,
			scriptService,
			hidden,
			serverHidden,
			playerDefaults,
			playerGUI,
			chatService,
			inputService,
			assetsService,
			filterService,
			achievementsService,
			coreUIService,
			stats,
			teams,
			datastoreService,
			httpService,
			insertService,
			purchasesService,
			captureService,
			presenceService,
			tweenService,
			preferencesService,
			ioService,
			worldsService,
			socialService,
		];

		var targetPositions = orderedChildren
			.Select((child, index) => (child, index))
			.ToDictionary(x => x.child, x => x.index);
		Instance[] childrenToMove = [.. Children.Where(targetPositions.ContainsKey)];
		Instance[] childrenToKeep = [.. Children.Where(c => !targetPositions.ContainsKey(c))];
		Instance[] sortedMovedChildren = [.. childrenToMove.OrderBy(c => targetPositions[c])];

		// Rebuild the Children list
		Children.Clear();

		int keptIndex = 0;
		for (int i = 0; i < sortedMovedChildren.Length + childrenToKeep.Length; i++)
		{
			Instance? movedChild = sortedMovedChildren.FirstOrDefault(c => targetPositions[c] == i);

			if (movedChild != null)
			{
				Children.Add(movedChild);
			}
			else if (keptIndex < childrenToKeep.Length)
			{
				Children.Add(childrenToKeep[keptIndex]);
				keptIndex++;
			}
		}

		// Add any remaining children at the end
		while (keptIndex < childrenToKeep.Length)
		{
			Children.Add(childrenToKeep[keptIndex]);
			keptIndex++;
		}

		// Update all indices
		for (int i = 0; i < Children.Count; i++)
		{
			Children[i].Index = i;
#if CREATOR
			Explorer.Move(Children[i]);
#endif
			if (Children[i].GDNode != null)
			{
				GDNode.MoveChild(Children[i].GDNode, i);
			}
		}

		environment.MoveChild(camera, 0);
		lighting.MoveChild(sunLight, 0);
		playerDefaults.MoveChild(inventory, 0);

		environment.CurrentCamera = (Camera)environment.FindChildByClass("Camera")!;

		// Use freelook in creator
#if CREATOR
		if (SessionType == SessionTypeEnum.Creator && CreatorContext?.Freelook != null)
			environment.CurrentCamera = CreatorContext.Freelook;
#endif

		return this;
	}

	public enum SessionTypeEnum
	{
		Client,
		Creator,
		Renderer
	}
}
