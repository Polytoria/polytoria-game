// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Datamodel;
using Polytoria.Datamodel.Services;
using Polytoria.Shared;
using Polytoria.Utils;
using Polytoria.Utils.Compression;
using Polytoria.Utils.DTOs;
using System;
using System.Collections.Generic;
using System.Linq;
using static Polytoria.Datamodel.Services.NetworkService;

namespace Polytoria.Networking.Synchronizers;

[Internal]
public sealed partial class NetworkReplicateSync : Instance
{
	private const int PlaceReplicationChunkSize = 300;
	private const double RemovedKeepTime = 30;
	internal NetworkService NetService = null!;
	private readonly List<Player> _placeQueue = [];

	// Queue for pending replicate data (waiting for node to spawn)
	private readonly Dictionary<string, List<NetReplicateData>> _pendingReplicates = [];
	private readonly Dictionary<string, ulong> _latestReplicate = [];

	public int InstanceLoadedCount = 0;
	public int InstanceToBeLoadedCount = 0;
	public event Action<int, int>? InstanceLoadedProgress;
	private readonly Dictionary<string, (ulong Seq, double Time)> _removedIDs = [];
	private ulong _recvSeq;
	private double _removedSweep;
	// Name of the place objects that are still missing, by network ID
	private readonly Dictionary<string, string> _missingWorldObjects = [];
	private readonly Dictionary<NetworkedObject, bool> _pendingSends = [];
	internal int WaitingReplicates;

	private static readonly bool _useNetworkLog = false;

	static NetworkReplicateSync()
	{
		_useNetworkLog = OS.HasFeature("netlog");
	}

	public override void Init()
	{
		SetProcess(true);
		base.Init();
	}

	public void SyncPlaceToPlayer(Player plr)
	{
		_placeQueue.Add(plr);
		SetProcess(true);
	}

	private void SendQueuedPlace()
	{
		if (IsDeleted || NetService.NetInstance == null)
		{
			_placeQueue.Clear();
			return;
		}

		int[] peers = [.. _placeQueue.Where(p => !p.IsDeleted && NetService.NetInstance.IsPeerConnected(p.PeerID)).Select(p => p.PeerID)];
		_placeQueue.Clear();
		if (peers.Length == 0) return;

		World game = NetService.Root;
		double packedAt = game.NetTime;
		NetReplicateData[] packed = PackNetObjs(game.GetReplicateDescendants());
		byte[] rawData = ZstdCompressionUtils.Compress(SerializeUtils.Serialize(packed));

		Dictionary<string, byte[]> transforms = new(packed.Length);
		foreach (NetReplicateData data in packed)
		{
			if (data.Transform != null) transforms[data.NetworkID] = data.Transform;
		}

		foreach (int peerID in peers)
		{
			game.NetSendAllPropUpdate(peerID);
			NetService.TransformSync.SendPlaceTransforms(peerID, transforms);
			RpcId(peerID, nameof(NetRecvChunk), rawData, true, packedAt);
		}
	}

	[NetRpc(AuthorityMode.Server, TransferMode = TransferMode.Reliable)]
	private async void NetRecvChunk(byte[] rawBytes, bool isPlaceReplicate, double packedAt)
	{
		_recvSeq++;
		ulong seq = _recvSeq;
		NetReplicateData[] netObjsData = SerializeUtils.Deserialize<NetReplicateData[]>(ZstdCompressionUtils.Decompress(rawBytes))!;
		foreach (NetReplicateData data in netObjsData)
		{
			if (_removedIDs.TryGetValue(data.NetworkID, out var removed) && removed.Seq < seq) _removedIDs.Remove(data.NetworkID);
			if (data.Transform != null) NetService.TransformSync.DropPendingTransformBefore(data.NetworkID, packedAt);
		}

		// Wait frame for all deletion to finish
		await Globals.Singleton.WaitFrame();
		await Globals.Singleton.WaitFrame();

		NetReplicateData[][] chunked = ArrayUtils.Chunk(netObjsData, PlaceReplicationChunkSize);

		foreach (NetReplicateData data in netObjsData)
		{
			// If already exists, continue
			if (Root.NetworkObjects.ContainsKey(data.NetworkID)) continue;
			if (isPlaceReplicate && _missingWorldObjects.TryAdd(data.NetworkID, data.Name))
			{
				InstanceToBeLoadedCount += 1;
			}
		}

		foreach (NetReplicateData[] chunk in chunked)
		{
			foreach (NetReplicateData data in chunk)
			{
				if (_useNetworkLog) { PT.Print($"[Net] [{NetService.LocalPeerID}] on the way {data.Name}"); }

				if (data.ParentNodeID == null)
				{
					if (_useNetworkLog) { PT.Print($"[Net] [{NetService.LocalPeerID}] {data.Name} no parent"); }
					CountInstanceLoaded(data.NetworkID);
					continue;
				}

				string parentID = data.ParentNodeID;
				string parentPath = data.ParentNodePath;
				NetworkedObject? parentNode = FindParent(parentID, parentPath);

				if (IsRemovedAfter(data.NetworkID, seq) || IsRemovedAfter(parentID, seq))
				{
					if (_useNetworkLog) { PT.Print($"[Net] [{NetService.LocalPeerID}] {data.Name} removed"); }
					if (!IsRemovedAfter(data.NetworkID, seq)) _removedIDs[data.NetworkID] = _removedIDs[parentID];
					CountInstanceLoaded(data.NetworkID);
					continue;
				}

				if (parentNode != null)
				{
					if (_useNetworkLog) { PT.Print($"[Net] [{NetService.LocalPeerID}] Chunk Replicate {data.Name}"); }
					ReplicateItem(parentNode, data);
				}
				else
				{
					List<NetReplicateData> value = GetPendingReplicates(parentID);
					if (_useNetworkLog) { PT.Print($"[Net] [{NetService.LocalPeerID}] Pending {data.Name}"); }
					value.Add(data);
				}
			}
			ReportLoadedProgress();
			// hope and prayers
			await Globals.Singleton.WaitFrame();
		}
	}

	private void ReplicateItem(NetworkedObject parent, NetReplicateData data)
	{
		try
		{
			parent.RecvReplicate(data);
		}
		catch (Exception ex)
		{
			PT.PrintErr($"[Net] Failed to replicate {data.ClassName} {data.Name} ({data.NetworkID}): {ex}");
		}

		if (NetService.Root.GetNetObjectFromID(data.NetworkID) == null)
		{
			// The object could not be created. Handle it like a removed one, so its descendants don't wait for it
			_recvSeq++;
			MarkRemoved(data.NetworkID, _recvSeq);
		}
		else
		{
			// Not counted yet if it failed before it got ready
			CountInstanceLoaded(data.NetworkID);
		}
	}

	// Fallsafe for pending replicates
	public override void Process(double delta)
	{
		base.Process(delta);

		if (_placeQueue.Count > 0)
		{
			SendQueuedPlace();
		}

		// Debugging magic key
		if (Input.IsActionJustPressed("magic"))
		{
			foreach ((string netID, string name) in _missingWorldObjects)
			{
				PT.Print(name, " netID: ", netID);
			}
		}

		// Check for pending replications
		if (_pendingReplicates.Count == 0)
		{
			SetProcess(false);
			return;
		}

		foreach (string key in _pendingReplicates.Keys.ToArray())
		{
			NetworkedObject? node = NetService.Root.GetNetObjectFromID(key);
			if (node != null)
			{
				FlushPendingReplicates(node);
			}
		}

		if (_pendingReplicates.Count == 0)
		{
			SetProcess(false);
		}
	}

	public void BroadcastChunk(NetworkedObject[] netObjs)
	{
		if (NetService.NetworkMode != NetworkModeEnum.Client) return;
		byte[] rawData = ZstdCompressionUtils.Compress(SerializeUtils.Serialize(PackNetObjs(netObjs)));

		//GD.PushWarning("Broadcast chunk ", netObjs.Length);

		Rpc(nameof(NetRecvChunk), rawData, false, NetService.Root.NetTime);
	}

	public static void MarkChunkOverride(NetworkedObject[] netObjs)
	{
		foreach (NetworkedObject item in netObjs)
		{
			item.ChunkBroadcastOverride = true;
			item.ExistInNetwork = true;
		}
	}

	private static NetReplicateData[] PackNetObjs(IReadOnlyList<NetworkedObject> netObjs)
	{
		return PackNetObjs(netObjs, 0, netObjs.Count);
	}

	private static NetReplicateData[] PackNetObjs(IReadOnlyList<NetworkedObject> netObjs, int start, int count)
	{
		List<NetReplicateData> netObjsData = new(count);
		Dictionary<NetworkedObject, string> parentPaths = [];

		int end = start + count;
		for (int i = start; i < end; i++)
		{
			NetworkedObject netObj = netObjs[i];
			// If no sync, continue
			if (netObj.GetType().IsDefinedCached(typeof(NoSyncAttribute), false)) continue;

			if (!netObj.ShouldReplicate) continue;

			try
			{
				NetReplicateData data = netObj.GetNetReplicateData(GetParentPath(netObj, parentPaths));
				data.IsSyncOnce = true;
				if (netObj is Dynamic dyn)
				{
					data.Transform = TransformPayloadDto.ToArray(dyn.GetLocalTransform());
				}
				netObjsData.Add(data);
			}
			catch (Exception ex)
			{
				PT.PrintErr($"[Net]Failed to pack {netObj.Name}: {ex.Message}");
				continue;
			}
			if (_useNetworkLog) { PT.Print($"[Net] Packing {netObj.Name}"); }
		}

		return [.. netObjsData];
	}

	private static string GetParentPath(NetworkedObject netObj, Dictionary<NetworkedObject, string> parentPaths)
	{
		if (netObj.NetworkParent is not NetworkedObject parent) return "";

		if (!parentPaths.TryGetValue(parent, out string? path))
		{
			path = parent.NetworkPath;
			parentPaths[parent] = path;
		}
		return path;
	}

	private List<NetReplicateData> GetPendingReplicates(string parentID)
	{
		if (!_pendingReplicates.TryGetValue(parentID, out List<NetReplicateData>? value))
		{
			value = [];
			_pendingReplicates[parentID] = value;
		}

		SetProcess(true);
		return value;
	}

	internal void CountInstanceLoaded(string netID)
	{
		// If object is not from world replicate, return
		if (!_missingWorldObjects.Remove(netID)) return;

		InstanceLoadedCount += 1;
		if (_missingWorldObjects.Count == 0 && !NetService.IsPlaceReplicationDone)
		{
			ReportLoadedProgress();
			NetService.NetWorldSyncd();
		}
	}

	private void ReportLoadedProgress()
	{
		if (InstanceToBeLoadedCount != 0 && !NetService.IsPlaceReplicationDone)
		{
			InstanceLoadedProgress?.Invoke(InstanceLoadedCount, InstanceToBeLoadedCount);
		}
	}

	public void SendNetReplicate(NetworkedObject netObj, bool isSyncOnce = false)
	{
		// if not client, return
		if (NetService.NetworkMode != NetworkModeEnum.Client) return;

		// don't sync if not ready
		if (!netObj.Root.IsLoaded) return;

		// If should not replicate, return
		if (netObj.IsDeleted || !netObj.ShouldReplicate) return;

		if (_useNetworkLog) { PT.Print($"[Net] Send Replicate {netObj.Name}"); }

		if (_pendingSends.Count == 0)
		{
			Callable.From(() => FlushNetReplicates()).CallDeferred();
		}

		_pendingSends[netObj] = isSyncOnce || _pendingSends.GetValueOrDefault(netObj);
	}

	internal void FlushNetReplicates(bool onlyInTree = false)
	{
		if (_pendingSends.Count == 0) return;

		List<NetReplicateData> data = new(_pendingSends.Count);
		Dictionary<NetworkedObject, string> parentPaths = [];
		List<string>? removed = null;
		List<(NetworkedObject, bool)>? notInTree = null;

		foreach ((NetworkedObject netObj, bool isSyncOnce) in _pendingSends)
		{
			if (netObj.IsDeleted)
			{
				if (NetService.IsServer && netObj.DeletedAsChild && netObj.NetworkedObjectID != "")
				{
					(removed ??= []).Add(netObj.NetworkedObjectID);
				}
				continue;
			}
			if (!netObj.ShouldReplicate) continue;

			if (onlyInTree && netObj.GDNode != null && GodotObject.IsInstanceValid(netObj.GDNode) && !netObj.GDNode.IsInsideTree())
			{
				(notInTree ??= []).Add((netObj, isSyncOnce));
				continue;
			}

			try
			{
				NetReplicateData netdata = netObj.GetNetReplicateData(GetParentPath(netObj, parentPaths));
				netdata.IsSyncOnce = isSyncOnce;

				if (netObj is Dynamic dyn)
				{
					netdata.Transform = NetService.TransformSync.GetReplicateTransform(dyn);
				}

				data.Add(netdata);
			}
			catch (Exception ex)
			{
				PT.PrintErr($"[Net] Failed to pack {netObj.Name}: {ex.Message}");
			}
		}

		_pendingSends.Clear();

		if (notInTree != null)
		{
			foreach ((NetworkedObject netObj, bool isSyncOnce) in notInTree)
			{
				_pendingSends[netObj] = isSyncOnce;
			}
			Callable.From(() => FlushNetReplicates()).CallDeferred();
		}

		if (data.Count != 0)
		{
			byte[] rawData = ZstdCompressionUtils.Compress(SerializeUtils.Serialize<NetReplicateData[]>([.. data]));
			if (NetService.IsServer)
			{
				NetService.NetInstance?.BroadcastMessage(BuildRpcPacket(nameof(NetRecvReplicate), rawData), TransferMode.Reliable);
			}
			else
			{
				Rpc(nameof(NetRecvReplicate), rawData);
			}
		}

		if (removed == null) return;

		foreach (string id in removed)
		{
			Rpc(nameof(NetRecvReplicateRemove), id);
		}
	}

	public void SendNetReplicateRemove(NetworkedObject netobj, long peerID = -1)
	{
		FlushNetReplicates(true);

		if (peerID != -1)
		{
			RpcId((int)peerID, nameof(NetRecvReplicateRemove), netobj.NetworkedObjectID);
		}
		else
		{
			Rpc(nameof(NetRecvReplicateRemove), netobj.NetworkedObjectID);
		}
	}

	[NetRpc(AuthorityMode.Authority, TransferMode = TransferMode.Reliable)]
	private async void NetRecvReplicate(byte[] rawBytes)
	{
		// Ignore if from server itself
		if (NetService.IsServer) return;
		_recvSeq++;
		ulong seq = _recvSeq;

		NetReplicateData[] netObjsData = SerializeUtils.Deserialize<NetReplicateData[]>(ZstdCompressionUtils.Decompress(rawBytes))!;
		HashSet<string>? preStored = null;

		foreach (NetReplicateData data in netObjsData)
		{
			if (_removedIDs.TryGetValue(data.NetworkID, out var removed) && removed.Seq < seq) _removedIDs.Remove(data.NetworkID);
			_latestReplicate[data.NetworkID] = seq;
			if (data.Transform != null && NetService.Root.GetNetObjectFromID(data.NetworkID) == null)
			{
				NetService.TransformSync.PreStoreReplicateTransform(data.NetworkID, data.Transform, RemoteSenderId);
				(preStored ??= []).Add(data.NetworkID);
			}
		}

		WaitingReplicates++;
		await Globals.Singleton.WaitFrame();
		WaitingReplicates--;

		foreach (NetReplicateData data in netObjsData)
		{
			bool latest = _latestReplicate.TryGetValue(data.NetworkID, out ulong latestSeq) && latestSeq == seq;
			if (latest) _latestReplicate.Remove(data.NetworkID);
			if (IsRemovedAfter(data.NetworkID, seq) || IsRemovedAfter(data.ParentNodeID, seq))
			{
				if (latest && !IsRemovedAfter(data.NetworkID, seq)) RemoveWithParent(data.NetworkID, _removedIDs[data.ParentNodeID!].Seq);
				NetService.TransformSync.DropPendingTransform(data.NetworkID);
				continue;
			}
			try
			{
				RecvNetReplicate(data);
			}
			catch (Exception ex)
			{
				PT.PrintErr($"[Net] Failed to replicate {data.Name}: {ex}");
			}
			if (data.Transform != null && preStored?.Contains(data.NetworkID) != true && NetService.Root.GetNetObjectFromID(data.NetworkID) != null)
			{
				NetService.TransformSync.RecvReplicateTransform(data.NetworkID, data.Transform, RemoteSenderId);
			}
		}
	}

	internal bool IsRemoved(string netID)
	{
		return _removedIDs.ContainsKey(netID);
	}

	private bool IsRemovedAfter(string? netID, ulong seq)
	{
		return netID != null && _removedIDs.TryGetValue(netID, out var removed) && removed.Seq > seq;
	}

	private void MarkRemoved(string netID, ulong seq)
	{
		double now = World.LocalClock;
		if (now - _removedSweep > 1)
		{
			_removedSweep = now;
			foreach (var (id, removed) in _removedIDs.ToArray())
			{
				if (now - removed.Time <= RemovedKeepTime) continue;
				_removedIDs.Remove(id);
				// Unreliable updates can arrive after the removal
				NetService.PropSync.DropPendingProps(id);
			}
		}
		_removedIDs[netID] = (seq, now);
		NetService.TransformSync.DropPendingTransform(netID);
		NetService.PropSync.DropPendingProps(netID);
		CountInstanceLoaded(netID);
		if (_pendingReplicates.Remove(netID, out List<NetReplicateData>? children))
		{
			foreach (NetReplicateData child in children)
			{
				MarkRemoved(child.NetworkID, seq);
			}
		}
		foreach (List<NetReplicateData> list in _pendingReplicates.Values)
		{
			list.RemoveAll(d => d.NetworkID == netID);
		}
	}

	private NetworkedObject? FindParent(string parentID, string parentPath)
	{
		NetworkedObject? parent = NetService.Root.GetNetObjectFromID(parentID);
		if (parent != null) return parent;

		parent = NetService.Root.GetNetObj(parentPath);
		if (parent != null && parent.ExistInNetwork && parent.NetworkedObjectID != parentID) return null;
		return parent;
	}

	private void RecvNetReplicate(NetReplicateData replicateData)
	{
		string parentID = replicateData.ParentNodeID;
		string parentNodePath = replicateData.ParentNodePath;

		if (_useNetworkLog) { PT.Print($"[Net] Recv Replicate {replicateData.Name}"); }

		NetworkedObject? parent = FindParent(parentID, parentNodePath);

		if (parent != null)
		{
			NetworkedObject? existingChild = NetService.Root.GetNetObjectFromID(replicateData.NetworkID);

			if (existingChild != null)
			{
				NetworkedObject? currentParent = existingChild.NetworkParent;

				if (currentParent != parent)
				{
					if (parent != existingChild)
					{
						if (_useNetworkLog) { PT.Print($"[Net] [@] Reparent {replicateData.Name}"); }

						existingChild.NetworkParent = parent;
					}
				}
			}
			else
			{
				if (_useNetworkLog) { PT.Print($"[Net] [+] Add {replicateData.Name}"); }
				ReplicateItem(parent, replicateData);
			}
		}
		else
		{
			// Parent not ready yet → queue
			List<NetReplicateData> value = GetPendingReplicates(parentID);
			if (_useNetworkLog) { PT.Print($"[Net] [?] Pending {replicateData.Name}"); }
			value.Add(replicateData);
		}
	}

	private void RemoveWithParent(string netID, ulong seq)
	{
		MarkRemoved(netID, seq);
		if (NetService.Root.GetNetObjectFromID(netID) is NetworkedObject obj) RemoveLocal(obj, seq);
	}

	private void RemoveLocal(NetworkedObject targetObj, ulong seq)
	{
		if (targetObj is Instance instance)
		{
			foreach (Instance child in instance.GetDescendants())
			{
				if (child.NetworkedObjectID != "") MarkRemoved(child.NetworkedObjectID, seq);
			}
		}
		targetObj.ForceDelete();
	}

	[NetRpc(AuthorityMode.Server, TransferMode = TransferMode.Reliable)]
	private async void NetRecvReplicateRemove(string nodePath)
	{
		if (NetService.IsServer) return;
		_recvSeq++;
		ulong seq = _recvSeq;
		MarkRemoved(nodePath, seq);

		WaitingReplicates++;
		await Globals.Singleton.WaitFrame();
		WaitingReplicates--;

		NetworkedObject? targetObj = NetService.Root.GetNetObjectFromID(nodePath);

		// If target still exists, remove
		if (targetObj != null)
		{
			if (_useNetworkLog) { PT.Print($"[Net] [-] Remove {targetObj.NetworkPath}"); }
			RemoveLocal(targetObj, seq);
		}
		else
		{
			if (_useNetworkLog) { PT.Print($"[Net] [-] [?] Net Obj doesn't exist {nodePath}"); }
		}
	}

	// Flush pending replicates
	public void FlushPendingReplicates(NetworkedObject netObj)
	{
		string netID = netObj.NetworkedObjectID;
		if (_pendingReplicates.TryGetValue(netID, out List<NetReplicateData>? queued))
		{
			_pendingReplicates.Remove(netID);
			if (_useNetworkLog) { PT.Print($"[Net] [{NetService.LocalPeerID}] Resolve Pending {netID}"); }
			foreach (NetReplicateData r in queued)
			{
				if (_useNetworkLog) { PT.Print($"[Net] [{NetService.LocalPeerID}] {netID} Resolve Pending Replicate {r.Name}"); }

				ReplicateItem(netObj, r);
			}
		}
	}

	public override void PreDelete()
	{
		SetProcess(false);
		_pendingSends.Clear();
		_placeQueue.Clear();
		_pendingReplicates.Clear();
		_removedIDs.Clear();
		_latestReplicate.Clear();
		_missingWorldObjects.Clear();
		InstanceLoadedProgress = null;
		base.PreDelete();
	}
}
