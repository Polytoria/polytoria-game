// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using MemoryPack;
using Polytoria.Attributes;
using Polytoria.Client;
using Polytoria.Client.Networking;
using Polytoria.Client.WebAPI;
using Polytoria.Client.WebAPI.Interfaces;
using Polytoria.Datamodel.Data;
using Polytoria.Networking;
using Polytoria.Networking.Interfaces;
using Polytoria.Networking.RateLimiters;
using Polytoria.Networking.Synchronizers;
using Polytoria.Schemas.API;
using Polytoria.Shared;
using Polytoria.Utils;
using Polytoria.Utils.DTOs;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;


namespace Polytoria.Datamodel.Services;

[ExplorerExclude, SaveIgnore, Internal]
public sealed partial class NetworkService : Instance
{
	private const int PingIntervalMs = 250; // Ping interval
	private const int AuthWaitTimeoutSec = 30; // Time wait before user disconnects due to auth timeout
	private const int HeartbeatIntervalSec = 10; // Server heartbeat interval
	private const int HeartbeatBeforeCheckPlayers = 5; // Server wait before checking players
	private const float ConnectTimeoutSec = 90; // Timeout kick if player stops loading
	private const float MaxConnectTimeSec = 600;
	private const float LoadProgressIntervalSec = 5;
	private const int NetObjDispatchTimeoutMs = 10000; // Time wait before NetObj dispatch is dropped

	// TODO: Narrow this down
	private const int MaxBroadcastPacketPerSec = 100;

	public const string TerminationMessage = "Your Polytoria account has been terminated, please visit the website for more info.";
	public const string AuthFailureMessage = "Authentication failure, Please try again.";
	public const string IntegrityFailureMessage = "Integrity failure, please update your client.";
	public const string NetworkModeMismatchMessage = "Network mode mismatch.";
	public const string MultipleDeviceMessage = "Another device is already playing using this account, please leave the game first then try again.";
	public const string OtherDeviceMessage = "This account joined the game from another device.";
	public const string ConnectTimeoutMessage = "Connection timeout";
	private const int MaxServerPhysicsSteps = 4;

	private static readonly Dictionary<NetworkInstance.NetInstanceErrorEnum, string> _netInstanceErrorMessages = new()
	{
		{ NetworkInstance.NetInstanceErrorEnum.DataChannelConnectFailure, "Couldn't connect to the data channel, please try rejoining" }
	};

	public event Action? ServerStarted;
	public event Action? ClientWorldReady;
	public event Action? ClientReady;
	public event Action? ClientConnectedToServer;
	public event Action<string, DisconnectionCodeEnum>? ClientDisconnected;
	public event Action<int>? PeerPreInit;

	public NetworkTransformSync TransformSync { get; private set; } = new();
	public NetworkPropSync PropSync { get; private set; } = new();
	public NetworkReplicateSync ReplicateSync { get; private set; } = new();
	public NetworkScriptSync ScriptSync { get; private set; } = new();

	public NetworkInstance? NetInstance = null;
	public bool IsServer = false;
	public bool IsDisconnected = false;
	public bool IsShuttingDown = false;
	public bool ClientConnected = false;
	private bool _clientReady;
	private readonly Dictionary<int, (int Count, double Time)> _loadProgress = [];

	// Peers that already got the full transform and script data, which is requested once while joining
	private readonly HashSet<int> _transformsServed = [];
	private readonly HashSet<int> _scriptsServed = [];

	private readonly Dictionary<string, NetworkedObject> _syncTargets = [];

	// Rate limiters
	private readonly Dictionary<int, RateLimiters> _peerRateLimiters = [];
	private readonly Lock _rateLimiterLock = new();

	private Players _players = null!;

	// List of active peer ids
	public List<int> ActivePeerIDs = [];

	public int LocalPeerID = 0;
	public bool IsReplicationDone = false;
	public bool IsPlaceReplicationDone = false;
	public bool IsTransformReplicateDone = false;
	public bool IsClientScriptReplicateDone = false;
	// Is production
	public bool IsProd = false;
	public NetworkModeEnum NetworkMode { get; set; } = NetworkModeEnum.Client;

	private ulong placeReplicationStartTime = 0;
	private readonly Dictionary<string, List<NetReplicateData>> _pendingReplications = [];
	private Godot.Timer _heartbeatTimer = null!;
	private ulong _heartbeatCount = 0;
	public ClientEntry Entry = null!;

	/// <summary>
	/// Integrity check layer for this network
	/// </summary>
	internal static IIntegrityCheck? IntegrityCheckLayer { get; set; }

	public void Attach(World game)
	{
		game.Network = this;
		Root = game;
		TransformSync.Name = "TransformSync";
		PropSync.Name = "PropSync";
		ReplicateSync.Name = "ReplicateSync";
		ScriptSync.Name = "ScriptSync";

		TransformSync.NetworkParent = this;
		PropSync.NetworkParent = this;
		ReplicateSync.NetworkParent = this;
		ScriptSync.NetworkParent = this;

		TransformSync.NetService = this;
		PropSync.NetService = this;
		ReplicateSync.NetService = this;
		ScriptSync.NetService = this;

		TransformSync.Root = game;
		PropSync.Root = game;
		ReplicateSync.Root = game;
		ScriptSync.Root = game;

		Globals.BeforeQuit += BeforeQuitHandler;
	}

	public override void PreDelete()
	{
		IsShuttingDown = true;
		Globals.BeforeQuit -= BeforeQuitHandler;

		if (NetInstance != null)
		{
			NetInstance.PeerConnected -= OnPeerConnected;
			NetInstance.PeerDisconnected -= OnPeerDisconnected;
			NetInstance.ClientConnected -= ConnectedToServer;
			NetInstance.ClientError -= ConnectionFailed;
			NetInstance.ClientDisconnected -= ServerDisconnected;
			NetInstance.MessageReceived -= OnMessageRecv;
			NetInstance.Shutdown();
			NetInstance = null;
		}

		if (_heartbeatTimer != null && GodotObject.IsInstanceValid(_heartbeatTimer))
		{
			_heartbeatTimer.Timeout -= ServerSendHeartbeat;
			_heartbeatTimer.Stop();
			_heartbeatTimer.QueueFree();
		}

		if (_players != null)
		{
			_players.PlayerAdded.Disconnect(OnPlayerAdded);
			_players.PlayerRemoved.Disconnect(OnPlayerRemoved);
		}

		ActivePeerIDs.Clear();
		_pendingReplications.Clear();
		lock (_rateLimiterLock)
		{
			_peerRateLimiters.Clear();
		}

		// Null all events
		ServerStarted = null;
		ClientWorldReady = null;
		ClientReady = null;
		ClientConnectedToServer = null;
		ClientDisconnected = null;
		PeerPreInit = null;

		Root.Network = null!;

		base.PreDelete();
	}

	private void BeforeQuitHandler()
	{
		if (ClientConnected)
		{
			DisconnectSelf();
		}
		else if (IsServer)
		{
			// The engine frees the connections at exit, while the network thread would still be using them
			NetInstance?.Shutdown();
		}
	}

	private void InitNodes()
	{
		_players = Root.FindChild<Players>("Players")!;
	}

	private void SetupNetwork()
	{
		Root.ListenToNetworkService();

		// The sync services are never renamed or moved, so their path only has to be worked out once
		foreach (NetworkedObject sync in new NetworkedObject[] { TransformSync, PropSync, ReplicateSync, ScriptSync })
		{
			sync.FixedRpcTarget = sync.NetworkPath;
			_syncTargets[sync.FixedRpcTarget] = sync;
		}
	}

	private void SetupPeer()
	{
		NetInstance?.MessageReceived += OnMessageRecv;
	}

	private static void ValidateAuthority(RpcDispatchEntry entry, NetworkedObject netObj, int originFromPeer, TransferMode tfm, InternalNetMsg.InternalNetMsgPayload netMsg)
	{
		// Check if packet flag matches
		if (entry.TransferMode == TransferMode.Reliable && tfm != TransferMode.Reliable) throw new NetworkException($"Flag mismatch (expected {entry.TransferMode} but got {tfm}) ({entry.Name})");

		if (entry.AuthorMode == AuthorityMode.Server)
		{
			// Check if is server
			if (originFromPeer != 1) throw new NetworkException($"Invalid authority, author mode is Server but is from peer {originFromPeer} ({entry.Name})");
		}
		else if (entry.AuthorMode == AuthorityMode.Authority)
		{
			// Check if is authority
			if (originFromPeer != 1 && originFromPeer != netObj.NetworkAuthority) throw new NetworkException($"Invalid authority, author is {netObj.NetworkAuthority} but is from peer {originFromPeer} ({entry.Name})");
		}
		else if (entry.AuthorMode == AuthorityMode.Any)
		{
			// Check if is authority
			if (originFromPeer != 1 && netMsg.BroadcastAll && entry.AllowToServerOnly) throw new NetworkException($"Broadcast to server only rule violation, from peer {originFromPeer} ({entry.Name})");
		}
	}

	private void OnMessageRecv(int fromPeer, byte[] data, TransferMode tfm)
	{
		if (NetInstance == null) return;
		try
		{
			InternalNetMsg.InternalNetMsgPayload netMsg = SerializeUtils.Deserialize<InternalNetMsg.InternalNetMsgPayload>(data)
				?? throw new NetworkException("Message is invalid");

			NetworkedObject? netObj = null;
			if (netMsg.Target.StartsWith("i:", StringComparison.Ordinal))
			{
				string networkId = netMsg.Target[2..];
				netObj = Root.GetNetObjectFromID(networkId);
				if (netObj == null || !netObj.IsPropReady)
				{
					DispatchWhenReady(fromPeer, netMsg, tfm, networkId);
					return;
				}
			}
			else if (!_syncTargets.TryGetValue(netMsg.Target, out netObj))
			{
				netObj = Root.GetNetObj(netMsg.Target);
			}

			if (netObj == null) return;

			if (!IsServer && tfm == TransferMode.Reliable && ReplicateSync.WaitingReplicates > 0 && netObj != ReplicateSync && netObj != TransformSync)
			{
				DispatchAfterReplcate(fromPeer, netMsg, tfm, netObj);
				return;
			}

			DispatchMessage(fromPeer, netMsg, tfm, netObj);
		}
		catch (Exception ex)
		{
			if (OS.IsDebugBuild())
			{
				PT.PrintErr("Invalid Packet: ", ex);
			}
		}
	}

	private async void DispatchAfterReplcate(int fromPeer, InternalNetMsg.InternalNetMsgPayload netMsg, TransferMode tfm, NetworkedObject netObj)
	{
		await Globals.Singleton.WaitFrame();
		// An object that left ServerHidden again has been replaced by a new one with the same ID
		NetworkedObject? target = netObj.IsDeleted ? Root.GetNetObjectFromID(netObj.NetworkedObjectID) : netObj;
		if (target != null) DispatchMessage(fromPeer, netMsg, tfm, target);
	}

	private async void DispatchWhenReady(int fromPeer, InternalNetMsg.InternalNetMsgPayload netMsg, TransferMode tfm, string networkId)
	{
		try
		{
			if (ReplicateSync.IsRemoved(networkId)) return;
			NetworkedObject? netObj = await Root.WaitForNetObjectAsync(networkId, NetObjDispatchTimeoutMs);
			if (netObj != null)
			{
				DispatchMessage(fromPeer, netMsg, tfm, netObj);
			}
			else if (!ReplicateSync.IsRemoved(networkId))
			{
				GD.PushWarning($"Deferred packet dropped, NetworkedObject with ID {networkId} did not exist or was not ready within {NetObjDispatchTimeoutMs}ms of dispatch");
			}
		}
		catch (Exception ex)
		{
			if (OS.IsDebugBuild())
			{
				PT.PrintErr("Invalid deferred packet: ", ex, "\nOrigin stack trace: ", netMsg.StackTrace);
			}
		}
	}

	private void DispatchMessage(int fromPeer, InternalNetMsg.InternalNetMsgPayload netMsg, TransferMode tfm, NetworkedObject netObj)
	{
		try
		{
			int originFromPeer = (fromPeer == 1 && netMsg.OriginSender != 0) ? netMsg.OriginSender : fromPeer;

			RpcDispatchEntry dispatch = RpcDispatchRegistry.GetEntry(netObj.GetType(), netMsg.TargetMethod);
			ValidateAuthority(dispatch, netObj, originFromPeer, tfm, netMsg);

			if (netMsg.BroadcastAll && IsServer)
			{
				bool canSend;

				if (originFromPeer != 1)
				{
					lock (_rateLimiterLock)
					{
						if (!_peerRateLimiters.TryGetValue(originFromPeer, out var rateLimiter)) return;
						if (tfm == TransferMode.Reliable)
						{
							canSend = rateLimiter.Reliable.TryAccept();
						}
						else
						{
							canSend = rateLimiter.Unreliable.TryAccept();
						}
					}
				}
				else
				{
					// Don't apply rate limit if server
					canSend = true;
				}

				netMsg.OriginSender = originFromPeer;

				if (canSend)
				{
					if (Globals.UseLogRPC) PT.Print($"Broadcast {dispatch.Name} from {originFromPeer} to all");
					NetInstance!.BroadcastMessageExcept(SerializeUtils.Serialize(netMsg), dispatch.TransferMode, dispatch.TransferChannel, originFromPeer);
				}
				else
				{
					if (Globals.UseLogRPC) PT.Print($"Blocked {dispatch.Name} from {originFromPeer}");
					return;
				}
			}

			if (originFromPeer == LocalPeerID) return;

			netObj.RemoteSenderId = originFromPeer;
			try
			{
				dispatch.InvokeWire(netObj, netMsg.ByteArrays);
			}
			catch (Exception ex)
			{
				if (OS.IsDebugBuild())
				{
					PT.PrintErr(dispatch.Name, " invoke failure: ", ex);
				}
			}
			finally
			{
				netObj.RemoteSenderId = 0;
			}
		}
		catch (Exception ex)
		{
			if (OS.IsDebugBuild())
			{
				PT.PrintErr("Invalid Packet: ", ex, "\nOrigin stack trace: ", netMsg.StackTrace);
			}
		}
	}

	/// <summary>
	/// Starts hosting
	/// </summary>
	/// <param name="port">Port to listen on, 0 picks a free one</param>
	/// <exception cref="NetworkException">The port can't be used</exception>
	public void CreateServer(int port = 0)
	{
		Engine.MaxPhysicsStepsPerFrame = MaxServerPhysicsSteps;
		SetupNetwork();
		RuntimeHelpers.RunClassConstructor(typeof(PropSyncRegistry).TypeHandle);
		InitNodes();

		if (Globals.IsInGDEditor)
		{
			GD.PushWarning("Server");
		}

		NetInstance = new();

		NetInstance.PeerConnected += OnPeerConnected;
		NetInstance.PeerDisconnected += OnPeerDisconnected;

		NetInstance.CreateServer(port);

		SetupPeer();

		LocalPeerID = 1;
		ActivePeerIDs.Add(1);
		IsServer = true;

		if (Globals.IsInGDEditor)
		{
			DisplayServer.WindowSetTitle("Polytoria - Server");
		}

		if (IsProd)
		{
			_heartbeatTimer = new() { OneShot = true };
			Globals.Singleton.AddChild(_heartbeatTimer);
			_heartbeatTimer.Timeout += ServerSendHeartbeat;
			ServerSendHeartbeat();
		}
		Root.Players.PlayerAdded.Connect(OnPlayerAdded);
		Root.Players.PlayerRemoved.Connect(OnPlayerRemoved);

		OnServerStarted();
		OnSessionStarted();
	}

	public async void CreateClient(string address, int port = 24221)
	{
		SetupNetwork();

		NetInstance = new();

		NetInstance.ClientConnected += ConnectedToServer;
		NetInstance.ClientError += ConnectionFailed;
		NetInstance.ClientDisconnected += ServerDisconnected;

		await NetInstance.CreateClient(address, port);

		SetupPeer();
		OnSessionStarted();
	}

	private async void ServerSendHeartbeat()
	{
		if (IsShuttingDown) return;
		_heartbeatCount++;

		try
		{
			APIHeartbeatResponse res = await PolyServerAPI.SendHeartbeat(Root.Players.GetPlayerIDArray());
			if (IsShuttingDown || IsDeleted) return;

			foreach (int r in res.Remove ?? [])
			{
				Player? player = Root.Players.GetPlayerByID(r);
				if (player != null)
				{
					DisconnectPeer(player.PeerID, TerminationMessage, DisconnectionCodeEnum.UserTerminated);
				}
			}
		}
		catch (Exception ex)
		{
			PT.PrintErr("Server heartbeat failure: ", ex);
		}
		finally
		{
			if (!IsShuttingDown && GodotObject.IsInstanceValid(_heartbeatTimer))
			{
				_heartbeatTimer.Start(HeartbeatIntervalSec);
			}
		}

		// Check for players in the server
		if (_heartbeatCount > HeartbeatBeforeCheckPlayers && Root.Players.AbsolutePlayersCount <= 0)
		{
			PT.Print("No players, shutting down");
			ShutdownServer();
		}
	}

	private void OnPlayerAdded(Player player)
	{
		if (IsProd)
		{
			Dictionary<string, string> data = new()
			{
				{ "userID", player.UserID.ToString() }
			};
			_ = PolyServerAPI.LogServerEvent(ServerEventType.ClientConnected, data);
		}
		OnPlayerChanged();
	}

	private void OnPlayerRemoved(Player player)
	{
		if (IsProd)
		{
			Dictionary<string, string> data = new()
			{
				{ "userID", player.UserID.ToString() }
			};
			_ = PolyServerAPI.LogServerEvent(ServerEventType.ClientDisconnected, data);
		}
		OnPlayerChanged();
	}

	private void OnPlayerChanged()
	{
		NetInstance?.AdaptBandwidth(_players.PlayersCount);
	}

	private async void OnPeerConnected(int peerID)
	{
		lock (_rateLimiterLock)
		{
			_peerRateLimiters.Add(peerID, new());
		}

		RpcId(peerID, nameof(NetRequestAuth), peerID);

		await Globals.Singleton.WaitAsync(AuthWaitTimeoutSec);
		if (IsShuttingDown || IsDeleted) return;
		Player? plr = _players.GetPlayerFromPeerID(peerID);
		if (plr == null)
		{
			DisconnectPeer(peerID, "Authentication Timeout", DisconnectionCodeEnum.AuthTimeout);
		}
	}

	private void OnPeerDisconnected(int peerID)
	{
		ActivePeerIDs.Remove(peerID);
		lock (_rateLimiterLock)
		{
			_peerRateLimiters.Remove(peerID);
		}
		TransformSync.ForgetPeer(peerID);
		_transformsServed.Remove(peerID);
		_scriptsServed.Remove(peerID);

		Player? plr = _players.GetPlayerFromPeerID(peerID);
		if (plr != null)
		{
			// Remove from peer ID
			_players.PeerIDToPlayer.Remove(peerID);

			_players.InvokePlayerRemoved(plr);
			plr.ForceDelete();

			foreach ((_, NetworkedObject obj) in Root.NetworkObjects)
			{
				if (obj is Physical p && p.NetTransformAuthority == peerID)
				{
					p.SetNetworkAuthority(null);
				}
			}
		}
	}

	internal async void DisconnectPeer(int peerID, string reason = "", DisconnectionCodeEnum code = DisconnectionCodeEnum.Kicked)
	{
		RpcId(peerID, nameof(NetRecvDisconnect), reason, (int)code);
		await Globals.Singleton.WaitAsync(3);
		if (IsShuttingDown || IsDeleted) return;
		NetInstance?.DisconnectPeer(peerID, true);
	}

	[NetRpc(AuthorityMode.Server, TransferMode = TransferMode.Reliable)]
	private void NetRecvDisconnect(string reason, int code)
	{
		DisconnectSelf(reason, (DisconnectionCodeEnum)code);
	}

	internal void DisconnectSelf(string reason = "", DisconnectionCodeEnum code = DisconnectionCodeEnum.Unknown)
	{
		if (IsDisconnected) return;
		PT.Print("Shutting down network instance.");
		IsDisconnected = true;
		IsShuttingDown = true;
		NetInstance?.Shutdown();
		Callable.From(() =>
		{
			ClientDisconnected?.Invoke(reason, code);
		}).CallDeferred();
	}

	private void OnTimeoutTimer()
	{
		if (!IsPlaceReplicationDone)
		{
			DisconnectSelf("Connection Timeout", DisconnectionCodeEnum.ConnectionTimeout);
		}
	}

	[NetRpc(AuthorityMode.Server, TransferMode = TransferMode.Reliable)]
	private void NetRequestAuth(int peerID)
	{
		LocalPeerID = peerID;

		if (Globals.IsInGDEditor)
		{
			GD.PushWarning($"Client ({peerID})");
		}

		ClientPlatformEnum platform = ClientPlatformEnum.Desktop;

		if (Globals.IsMobileBuild)
		{
			platform = ClientPlatformEnum.Mobile;
		}

		string platformName = Globals.ResolveCurrentPlatform();

		byte[] pk = [];

		if (IntegrityCheckLayer != null)
		{
			pk = IntegrityCheckLayer.Generate(platformName);
		}

		RpcId(1, nameof(NetAuthResponse), Entry.TestUserID, PolyAuthAPI.Token, (int)NetworkMode, (int)platform, platformName, pk);
	}


	[NetRpc(AuthorityMode.Any, TransferMode = TransferMode.Reliable)]
	private async void NetAuthResponse(int testUserID, string userToken, int networkMode, int platform, string platformStr, byte[] pk)
	{
		if (NetInstance == null) return;
		int peerID = RemoteSenderId;

		if (IntegrityCheckLayer != null)
		{
			try
			{
				if (!IntegrityCheckLayer.Validate(pk, platformStr))
				{
					throw new Exception();
				}
			}
			catch
			{
				DisconnectPeer(peerID, IntegrityFailureMessage, DisconnectionCodeEnum.IntegrityFail);
				return;
			}
		}

		if (networkMode != (int)NetworkMode)
		{
			// Network type mismatch, kick
			DisconnectPeer(peerID, NetworkModeMismatchMessage, DisconnectionCodeEnum.NetworkModeMismatch);
			return;
		}

		APIValidateResponse validateRes;
		APIUserInfo userData;
		try
		{
			validateRes = new() { CanChat = true, UserID = testUserID, IsCreator = false, IsAgeRestricted = false };
			if (OS.HasFeature("offline") || (Root.Entry != null && Root.Entry.IsSoloTest))
			{
				// Offline data
				validateRes.IsCreator = true;
				userData = new() { Username = "Player" + testUserID.ToString(), Id = testUserID, IsStaff = false };
			}
			else if (IsProd)
			{
				validateRes = await AuthenticatePlayer(userToken);
				userData = await PolyAPI.GetUserFromID(validateRes.UserID);
			}
			else
			{
				userData = await PolyAPI.GetUserFromID(validateRes.UserID);
			}

			if (Root.WorldInfo.HasValue)
			{
				if (Root.WorldInfo.Value.Creator.Type == "guild")
				{
					APIGuildInfo guildInfo = await PolyAPI.GetGuildFromID(Root.WorldInfo.Value.Creator.Id);
					validateRes.IsCreator = guildInfo.Creator.Id == userData.Id ? true : false;
				}
			}
		}
		catch (Exception e)
		{
			PT.PrintErr("Auth failure: ", e);
			DisconnectPeer(peerID, AuthFailureMessage, DisconnectionCodeEnum.AuthFailure);
			return; // Exit early if authentication failed
		}

		// If no longer in the game after authentication, stop here
		if (IsShuttingDown || IsDeleted || NetInstance == null || !NetInstance.IsPeerConnected(peerID)) return;

		string username = userData.Username;

		// Check for existing player
		if (_players.GetPlayerFromPeerID(peerID) != null)
		{
			DisconnectPeer(peerID, MultipleDeviceMessage, DisconnectionCodeEnum.MultipleDeviceNotAllowed);
			return;
		}

		if (_players.GetPlayer(username) is Player existing)
		{
			DisconnectPeer(existing.PeerID, OtherDeviceMessage, DisconnectionCodeEnum.MultipleDeviceNotAllowed);
			OnPeerDisconnected(existing.PeerID);
		}

		// Create player based on auth data

		Player plr = Globals.LoadInstance<Player>(Root)!;

		// Add to peer id lookup
		_players.PeerIDToPlayer.TryAdd(peerID, plr);

		plr.PeerID = peerID;
		plr.UserID = userData.Id;
		plr.Name = username;
		plr.IsAdmin = userData.IsStaff;
		plr.UserRoleClass = userData.UserRoleClass ?? "";
		// Apply validation data
		plr.IsCreator = validateRes.IsCreator;
		plr.IsAgeRestricted = validateRes.IsAgeRestricted;
		plr.CanChat = validateRes.CanChat;

		plr.UserPlatform = (ClientPlatformEnum)platform;

		if (plr.IsAdmin)
		{
			// Admin chat color
			plr.ChatColor = Color.FromHtml("#DD5555");
		}
		else if (Root.PlayerDefaults.ChatColorsEnabled)
		{
			plr.ChatColor = Player.ChatColorFromUserID(userData.Id);
		}
		else
		{
			// Default chat color
			plr.ChatColor = Root.PlayerDefaults.ChatColor;
		}

		// Assign network authorties
		plr.SetNetworkAuthority(peerID, true);
		plr.NetTransformAuthority = peerID;
		if (!_players.UseServerAuthority)
		{
			// Assign property ownership if server authority mode is off
			plr.NetPropAuthority = peerID;
		}

		// Insert default character on client
		if (NetworkMode == NetworkModeEnum.Client)
		{
			Root.Insert.InitializeDefaultNPC(plr);
		}

		plr.Parent = _players;

		plr.Anchored = true;
		plr.IsReady = false;

		// Copy instances from player default
		foreach (Instance item in Root.PlayerDefaults.GetChildren())
		{
			if (item is Inventory) continue;
			NetworkedObject a = item.Clone();
			if (a is Instance i)
			{
				i.Parent = plr;
			}
		}

		PeerPreInit?.Invoke(peerID);
		ReplicateSync.SyncPlaceToPlayer(plr);

		// Connection timeout
		double start = World.LocalClock;
		_loadProgress[peerID] = (0, start);
		while (true)
		{
			await Globals.Singleton.WaitAsync(LoadProgressIntervalSec);
			if (IsShuttingDown || IsDeleted || plr.IsDeleted || plr.IsReady || !_loadProgress.TryGetValue(peerID, out var progress)) break;
			double now = World.LocalClock;
			if (now - progress.Time > ConnectTimeoutSec || now - start > MaxConnectTimeSec)
			{
				DisconnectPeer(peerID, ConnectTimeoutMessage, DisconnectionCodeEnum.ConnectTimeout);
				plr.ForceDelete();
				break;
			}
		}
		_loadProgress.Remove(peerID);
	}

	[NetRpc(AuthorityMode.Any, TransferMode = TransferMode.Reliable)]
	private void NetLoadProgress(int count)
	{
		if (_loadProgress.TryGetValue(RemoteSenderId, out var progress) && count > progress.Count)
		{
			_loadProgress[RemoteSenderId] = (count, World.LocalClock);
		}
	}

	private async void SendLoadProgress()
	{
		while (!_clientReady && ClientConnected && !IsShuttingDown && !IsDeleted)
		{
			RpcId(1, nameof(NetLoadProgress), Root.NetworkObjects.Count + (NetInstance?.ProcessedMessages ?? 0));
			await Globals.Singleton.WaitAsync(LoadProgressIntervalSec);
		}
	}

	private void ConnectedToServer()
	{
		PT.Print("Connected to server");
		ClientConnected = true;
		ClientConnectedToServer?.Invoke();
		placeReplicationStartTime = Time.GetTicksMsec();
		SendLoadProgress();
	}

	private void ConnectionFailed(NetworkInstance.NetInstanceErrorEnum netInstanceError)
	{
		PT.Print("NetInstance Failure");
		string errMsg = "Network Instance Failure";
		if (_netInstanceErrorMessages.TryGetValue(netInstanceError, out var preMsg))
		{
			errMsg = preMsg;
		}
		DisconnectSelf(errMsg, DisconnectionCodeEnum.NetInstanceFailure);
	}

	private void ServerDisconnected()
	{
		ClientConnected = false;
		// wait one frame in case of disconnected due to other reasons
		Callable.From(() =>
		{
			if (!IsDisconnected)
			{
				PT.Print("Disconnected from server");
				DisconnectSelf("Disconnected from server", DisconnectionCodeEnum.Unknown);
			}
		}).CallDeferred();
	}

	private void OnServerStarted()
	{
		PT.Print("Polytoria Server Started");
		if (IsProd)
		{
			_ = PolyServerAPI.LogServerEvent(ServerEventType.ServerStarted);
		}
		ServerStarted?.Invoke();
	}

	public async void ShutdownServer()
	{
		if (IsShuttingDown) return;
		IsShuttingDown = true;

		try
		{
			if (IsProd)
			{
				await PolyServerAPI.LogServerEvent(ServerEventType.ServerStopped);
			}
		}
		catch (Exception ex)
		{
			PT.PrintErr("Failed to report server shutdown: ", ex);
		}
		finally
		{
			Globals.Singleton.Quit();
		}
	}

	private static void OnSessionStarted()
	{
		PT.Print("Polytoria Network session started");
	}

	public static async Task<APIValidateResponse> AuthenticatePlayer(string token)
	{
		return await PolyServerAPI.ValidatePlayer(token);
	}

	/// <summary>
	/// Called by World Replication when transform is ready
	/// </summary>
	internal void NetWorldSyncd()
	{
		if (IsPlaceReplicationDone)
		{
			return;
		}
		IsPlaceReplicationDone = true;

		InitNodes();

		PT.Print("[Client] World Replicated");
		RpcId(1, nameof(NetReqAllTransform));
	}

	/// <summary>
	/// Called by TransformSync when transform is ready
	/// </summary>
	internal void NetTransformSyncd()
	{
		if (IsTransformReplicateDone)
		{
			return;
		}
		IsTransformReplicateDone = true;
		PT.Print("[Client] Transform Replicated");

		// Request for Localplayer
		if (_players != null)
		{
			RpcId(1, nameof(NetReqAllScripts));
		}
		else
		{
			DisconnectSelf("INTERNAL BUG: Players not found, at transform sync flow", DisconnectionCodeEnum.PlayersNotFound);
		}
	}

	/// <summary>
	/// Called by ClientScriptSync when scripts is ready
	/// </summary>
	internal void NetScriptSyncd()
	{
		if (IsClientScriptReplicateDone)
		{
			return;
		}
		IsClientScriptReplicateDone = true;

		IsReplicationDone = true;

		PT.Print("[Client] Script Replicated");
		ClientWorldReady?.Invoke();

		PT.Print("[Client] Replication done in: ", (Time.GetTicksMsec() - placeReplicationStartTime) / 1000, "s");

		// Request for Localplayer
		if (_players != null)
		{
			_players.ReqLocalPlayer();
		}
		else
		{
			DisconnectSelf("INTERNAL BUG: Players not found, at script sync flow", DisconnectionCodeEnum.PlayersNotFound);
		}
	}

	[NetRpc(AuthorityMode.Any, TransferMode = TransferMode.Reliable)]
	private void NetReqAllTransform()
	{
		if (!IsFirstRequestOfPlayer(RemoteSenderId, _transformsServed)) return;
		TransformSync.SyncAllTransformToPeer(RemoteSenderId);
	}

	[NetRpc(AuthorityMode.Any, TransferMode = TransferMode.Reliable)]
	private void NetReqAllScripts()
	{
		if (!IsFirstRequestOfPlayer(RemoteSenderId, _scriptsServed)) return;
		ScriptSync.SyncScriptsToPeer(RemoteSenderId);
	}

	private bool IsFirstRequestOfPlayer(int peerID, HashSet<int> served)
	{
		return Root.Players.GetPlayerFromPeerID(peerID) != null && served.Add(peerID);
	}

	// Emit when localplayer is ready
	public void OnLocalPlayerReady()
	{
		if (Globals.IsInGDEditor)
		{
			DisplayServer.WindowSetTitle($"Polytoria - Client [{LocalPeerID}]");
		}

		Rpc(nameof(NetPlayerReportReady));
	}

	// Emit when player reports itself as ready
	[NetRpc(AuthorityMode.Any, TransferMode = TransferMode.Reliable, CallLocal = true, AllowToServerOnly = false)]
	private void NetPlayerReportReady()
	{
		int peerID = RemoteSenderId;
		Player? plr = Root.Players.GetPlayerFromPeerID(peerID);

		if (plr != null && !plr.IsReady)
		{
			ActivePeerIDs.Remove(peerID);
			ActivePeerIDs.Add(peerID);

			if (IsServer)
			{
				plr.IsReady = true;
				plr.Anchored = false;
				plr.Respawn();
				Root.Players.InvokePlayerAdded(plr);
				RpcId(peerID, nameof(NetRecvReportReady));
			}
		}
	}

	[NetRpc(AuthorityMode.Server, TransferMode = TransferMode.Reliable)]
	private void NetRecvReportReady()
	{
		_clientReady = true;
		ClientReady?.Invoke();

		// Dispatch run client scripts
		try
		{
			Root.DispatchClientScriptRun();
		}
		catch (Exception ex)
		{
			PT.PrintErr(ex);
		}
	}

	// Check authority (if is server/authority, return true)
	public static bool CheckAuthority(int peerID, int authorityID)
	{
		if (Globals.CurrentAppEntry != Globals.AppEntryEnum.Client) { return true; }
		return peerID == 1 || peerID == authorityID;
	}

	[MemoryPackable]
	public partial struct NetReplicateData()
	{
		[JsonInclude] public string Name = null!;
		[JsonInclude] public string ClassName = null!;
		[JsonInclude] public string ParentNodePath = null!;
		[JsonInclude] public string ParentNodeID = null!;
		[JsonInclude] public int Authority;
		[JsonInclude] public string NetworkID = "";
		[JsonInclude] public NetPropReplicateData[] Props = [];
		[JsonInclude] public bool IsSyncOnce = false;
		[JsonInclude] public int Index = 0;
		[JsonInclude] public int Sequence = 0;
		[JsonInclude] public byte[]? Transform;

		public override readonly bool Equals(object? obj)
		{
			return obj is NetReplicateData n && n.NetworkID == NetworkID;
		}

		public override readonly int GetHashCode()
		{
			return NetworkID.GetHashCode();
		}

		public static bool operator ==(NetReplicateData left, NetReplicateData right)
		{
			return left.Equals(right);
		}

		public static bool operator !=(NetReplicateData left, NetReplicateData right)
		{
			return !(left == right);
		}
	}

	[MemoryPackable]
	public partial struct NetPropReplicateData()
	{
		[JsonInclude] public ushort Index;
		[JsonInclude] public byte[] ValueRaw = null!;
		[JsonInclude] public long Sequence = 0;
	}

	[MemoryPackable]
	public partial class NetPropNetworkedObjectRef
	{
		[JsonInclude] public string NetID = null!;
	}

	[MemoryPackable]
	public partial struct NetBatchTransformData()
	{
		[JsonInclude]
		public string NetID = null!;
		[JsonInclude]
		public byte[] Value = null!;
	}

	[MemoryPackable]
	public partial struct NetBatchScriptData()
	{
		[JsonInclude]
		public string NetID = null!;
		[JsonInclude]
		public byte[] Bytecode = null!;
	}

	public enum DisconnectionCodeEnum
	{
		Unknown,
		ConnectionFailure,
		ConnectionTimeout,
		Kicked,
		UserTerminated,
		AuthFailure,
		MultipleDeviceNotAllowed,
		NetworkModeMismatch,
		PlayerNotFound,
		PlayersNotFound,
		DatamodelGone,
		StatusFetchFailure,
		Teleport,
		AuthTimeout,
		AFK,
		ConnectTimeout,
		IntegrityFail,
		NetInstanceFailure
	}

	public enum NetworkModeEnum
	{
		Client,
		Creator,
		Renderer
	}

	[ScriptEnum]
	public enum ClientPlatformEnum
	{
		Desktop,
		Mobile,
		VR
	}

	private class RateLimiters
	{
		public SlidingWindowRateLimiter Reliable = new(MaxBroadcastPacketPerSec, TimeSpan.FromSeconds(1));
		public SlidingWindowRateLimiter Unreliable = new(MaxBroadcastPacketPerSec, TimeSpan.FromSeconds(1));
	}
}
