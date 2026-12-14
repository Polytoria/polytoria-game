// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using MemoryPack;
using Polytoria.Attributes;
using Polytoria.Datamodel;
using Polytoria.Datamodel.Data;
using Polytoria.Datamodel.Services;
using Polytoria.Shared;
using Polytoria.Utils;
using Polytoria.Utils.DTOs;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using static Polytoria.Datamodel.Services.NetworkService;

namespace Polytoria.Networking.Synchronizers;

[Internal]
public sealed partial class NetworkPropSync : Instance
{
	private const double BatchInterval = 0.05;

	internal NetworkService NetService = null!;

	// Queue of pending prop updates (waiting for their NetworkedObject to spawn)
	private readonly Dictionary<string, List<NetPropReplicateData>> _pendingProps = [];

	// Queue of pending references (waiting for recipient to spawn)
	public readonly Dictionary<string, List<(NetPropNetworkedObjectRef, NetworkedObject)>> PendingRefs = [];

	// Batch broadcasts list
	private readonly List<BatchBroadcastData> _batchBroadcasts = [];
	private readonly Dictionary<(int ExcludePeer, bool Unreliable), int> _broadcastGroupIndices = [];
	private readonly List<List<BatchBroadcastData>> _broadcastGroups = [];
	private readonly Dictionary<string, (int Index, int Count)> _propGroups = new(StringComparer.Ordinal);
	private BatchPropEntry[] _propEntries = [];
	private BatchPropObjectData[] _propObjects = [];
	private ArrayBufferWriter<byte> _serializedProps = new();
	private double _batchTimer = 0.0;

	private static readonly bool _useNetworkLog = false;

	static NetworkPropSync()
	{
		_useNetworkLog = OS.HasFeature("netlog");
	}

	public override void Init()
	{
		SetProcess(true);
		base.Init();
	}

	public override void Process(double delta)
	{
		base.Process(delta);
		if (NetService.IsServer)
		{
			_batchTimer += delta;

			if (_batchTimer >= BatchInterval)
			{
				if (_batchBroadcasts.Count > 0)
					BroadcastBatchedProps();
				_batchBroadcasts.Clear();
				_batchTimer = 0.0;
			}
		}
	}

	public override void PreDelete()
	{
		SetProcess(false);
		_pendingProps.Clear();
		PendingRefs.Clear();
		_batchBroadcasts.Clear();
		base.PreDelete();
	}

	public static T DeserializeRpcArg<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] T>(byte[] data)
	{
		try
		{
			return SerializeUtils.Deserialize<T>(data)!;
		}
		catch (Exception ex)
		{
			PT.PrintErr("Failed to deserialize RPC argument: ", ex);
			throw;
		}
	}

	public static byte[] SerializePropValue(object? propValue)
	{
		if (propValue == null)
		{
			return [];
		}

		if (propValue is Vector2 v2) propValue = new Vector2Dto(v2);
		else if (propValue is Vector3 v3) propValue = new Vector3Dto(v3);
		else if (propValue is Quaternion q) propValue = new UnitQuaternionDto(q);
		else if (propValue is Color c) propValue = new ColorDto(c);
		else if (propValue is Transform3D t) propValue = new Transform3DDto(t);
		else if (propValue is ColorSeries cs) propValue = new ColorSeriesDto(cs);
		else if (propValue is NumberSeries ns) propValue = new NumberSeriesDto(ns);
		else if (propValue is NumberRange nr) propValue = new NumberRangeDto(nr);
		else if (propValue is UIScale us) propValue = new UIScaleDto(us);
		else if (propValue is Variant v) propValue = new VariantDto(v);

		Type propType = propValue.GetType();

		if (propType.IsEnum)
		{
			// Enums serialized as int
			int intValue = Convert.ToInt32(propValue);
			return SerializeUtils.Serialize(intValue);
		}

		return SerializeUtils.Serialize(propType, propValue);
	}

	public static object? DeserializePropValue(byte[] data, Type targetType)
	{
		if (data.Length == 0)
		{
			return null;
		}
		if (targetType.IsAssignableTo(typeof(NetworkedObject)))
		{
			if (data.Length == 0)
			{
				return null;
			}

			NetPropNetworkedObjectRef nref = SerializeUtils.Deserialize<NetPropNetworkedObjectRef>(
				data
			)!;

			return nref;
		}

		object? intermediateValue = null;

		if (targetType == typeof(Vector2))
		{
			Vector2Dto? dto = SerializeUtils.Deserialize<Vector2Dto?>(data);
			if (dto != null) intermediateValue = dto.ToVector2();
		}
		else if (targetType == typeof(Vector3))
		{
			Vector3Dto? dto = SerializeUtils.Deserialize<Vector3Dto?>(data);
			if (dto != null) intermediateValue = dto.ToVector3();
		}
		else if (targetType == typeof(Quaternion))
		{
			UnitQuaternionDto? dto = SerializeUtils.Deserialize<UnitQuaternionDto?>(data);
			if (dto != null) intermediateValue = dto.ToQuaternion();
		}
		else if (targetType == typeof(Color))
		{
			ColorDto? dto = SerializeUtils.Deserialize<ColorDto?>(data);
			if (dto != null) intermediateValue = dto.ToColor();
		}
		else if (targetType == typeof(Transform3D))
		{
			Transform3DDto? dto = SerializeUtils.Deserialize<Transform3DDto?>(data);
			if (dto != null) intermediateValue = dto.ToTransform3D();
		}
		else if (targetType == typeof(ColorSeries))
		{
			ColorSeriesDto? dto = SerializeUtils.Deserialize<ColorSeriesDto?>(data);
			if (dto != null) intermediateValue = dto.ToColorRange();
		}
		else if (targetType == typeof(NumberSeries))
		{
			NumberSeriesDto? dto = SerializeUtils.Deserialize<NumberSeriesDto?>(data);
			if (dto != null) intermediateValue = dto.ToNumberSeries();
		}
		else if (targetType == typeof(NumberRange))
		{
			NumberRangeDto? dto = SerializeUtils.Deserialize<NumberRangeDto?>(data);
			if (dto != null) intermediateValue = dto.ToNumberRange();
		}
		else if (targetType == typeof(UIScale))
		{
			UIScaleDto? dto = SerializeUtils.Deserialize<UIScaleDto?>(data);
			if (dto != null) intermediateValue = dto.ToUIScale();
		}
		else if (targetType == typeof(Variant))
		{
			VariantDto? dto = SerializeUtils.Deserialize<VariantDto?>(data);
			if (dto != null) intermediateValue = dto.ToVariant();
		}
		else
		{
			// Standard source-generated type info
			if (targetType.IsEnum)
			{
				int enumValue = SerializeUtils.Deserialize<int>(data);
				if (Enum.IsDefined(targetType, enumValue))
				{
					intermediateValue = Enum.ToObject(targetType, enumValue);
				}
				else
				{
					PT.PrintErr("Enum not defined: ", targetType.Name, ": ", enumValue);
					return null;
				}
			}
			else
			{
				try
				{
					intermediateValue = SerializeUtils.Deserialize(targetType, data);
				}
				catch (Exception ex)
				{
					PT.PrintErr(ex);
					return null;
				}
			}
		}

		return intermediateValue;
	}

	public static async Task<byte[]> SerializePropValueAsync(object? propValue)
	{
		if (propValue == null)
		{
			return [];
		}
		if (propValue is Vector2 v2) propValue = new Vector2Dto(v2);
		else if (propValue is Vector3 v3) propValue = new Vector3Dto(v3);
		else if (propValue is Quaternion q) propValue = new UnitQuaternionDto(q);
		else if (propValue is Color c) propValue = new ColorDto(c);
		else if (propValue is Transform3D t) propValue = new Transform3DDto(t);
		else if (propValue is ColorSeries cs) propValue = new ColorSeriesDto(cs);
		else if (propValue is NumberSeries ns) propValue = new NumberSeriesDto(ns);
		else if (propValue is NumberRange nr) propValue = new NumberRangeDto(nr);
		else if (propValue is UIScale us) propValue = new UIScaleDto(us);
		else if (propValue is Variant v) propValue = new VariantDto(v);
		Type propType = propValue.GetType();

		using var ms = new MemoryStream();
		if (propType.IsEnum)
		{
			// Enums serialized as int
			int intValue = Convert.ToInt32(propValue);
			await SerializeUtils.SerializeAsync(ms, intValue);
		}
		else
		{
			await SerializeUtils.SerializeAsync(propType, ms, propValue);
		}
		return ms.ToArray();
	}

	public static async Task<object?> DeserializePropValueAsync(byte[] data, Type targetType)
	{
		if (data.Length == 0)
		{
			return null;
		}
		using MemoryStream mem = new(data);
		if (targetType.IsAssignableTo(typeof(NetworkedObject)))
		{
			if (data.Length == 0)
			{
				return null;
			}
			NetPropNetworkedObjectRef? nref = await SerializeUtils.DeserializeAsync<NetPropNetworkedObjectRef>(
				mem
			)!;
			return nref;
		}
		object? intermediateValue = null;
		if (targetType == typeof(Vector2))
		{
			Vector2Dto? dto = await SerializeUtils.DeserializeAsync<Vector2Dto?>(mem);
			if (dto != null) intermediateValue = dto.ToVector2();
		}
		else if (targetType == typeof(Vector3))
		{
			Vector3Dto? dto = await SerializeUtils.DeserializeAsync<Vector3Dto?>(mem);
			if (dto != null) intermediateValue = dto.ToVector3();
		}
		else if (targetType == typeof(Quaternion))
		{
			UnitQuaternionDto? dto = await SerializeUtils.DeserializeAsync<UnitQuaternionDto?>(mem);
			if (dto != null) intermediateValue = dto.ToQuaternion();
		}
		else if (targetType == typeof(Color))
		{
			ColorDto? dto = await SerializeUtils.DeserializeAsync<ColorDto?>(mem);
			if (dto != null) intermediateValue = dto.ToColor();
		}
		else if (targetType == typeof(Transform3D))
		{
			Transform3DDto? dto = await SerializeUtils.DeserializeAsync<Transform3DDto?>(mem);
			if (dto != null) intermediateValue = dto.ToTransform3D();
		}
		else if (targetType == typeof(ColorSeries))
		{
			ColorSeriesDto? dto = await SerializeUtils.DeserializeAsync<ColorSeriesDto?>(mem);
			if (dto != null) intermediateValue = dto.ToColorRange();
		}
		else if (targetType == typeof(NumberSeries))
		{
			NumberSeriesDto? dto = await SerializeUtils.DeserializeAsync<NumberSeriesDto?>(mem);
			if (dto != null) intermediateValue = dto.ToNumberSeries();
		}
		else if (targetType == typeof(NumberRange))
		{
			NumberRangeDto? dto = await SerializeUtils.DeserializeAsync<NumberRangeDto?>(mem);
			if (dto != null) intermediateValue = dto.ToNumberRange();
		}
		else if (targetType == typeof(UIScale))
		{
			UIScaleDto? dto = await SerializeUtils.DeserializeAsync<UIScaleDto?>(mem);
			if (dto != null) intermediateValue = dto.ToUIScale();
		}
		else if (targetType == typeof(Variant))
		{
			VariantDto? dto = await SerializeUtils.DeserializeAsync<VariantDto?>(mem);
			if (dto != null) intermediateValue = dto.ToVariant();
		}
		else
		{
			// Standard source-generated type info
			if (targetType.IsEnum)
			{
				int enumValue = await SerializeUtils.DeserializeAsync<int>(mem);
				if (Enum.IsDefined(targetType, enumValue))
				{
					intermediateValue = Enum.ToObject(targetType, enumValue);
				}
				else
				{
					PT.PrintErr("Enum not defined: ", targetType.Name, ": ", enumValue);
					return null;
				}
			}
			else
			{
				try
				{
					intermediateValue = await SerializeUtils.DeserializeAsync(targetType, mem);
				}
				catch (Exception ex)
				{
					PT.PrintErr(ex);
					return null;
				}
			}
		}
		return intermediateValue;
	}

	public void BroadcastPropUpdate(NetworkedObject netObj, PropSyncProp prop, object? propValue, bool unreliable)
	{
		if (!netObj.IsNetworkReady) return;
		if (!netObj.Root.IsLoaded) return;

		if (propValue is NetworkedObject nobj)
		{
			propValue = nobj.GetObjectRef();
			if (propValue == null)
			{
				return;
			}
		}
		string netID = netObj.NetworkedObjectID;
		byte[] data = prop.Serialize(propValue);
		long sequence = netObj.GetSequenceForProp(prop);

		_batchBroadcasts.Add(new() { NetID = netID, PropIndex = (ushort)prop.Index, PropValueRaw = data, IsUnreliable = unreliable, ExcludePeer = -1, Sequence = sequence });
	}

	public void NetSendAllPropUpdate(NetworkedObject netObj, int toPeerId)
	{
		NetPropReplicateData[] propData = netObj.GetNetPropReplicateData();
		string netID = netObj.NetworkedObjectID;

		RpcId(toPeerId, nameof(NetRecvPropUpdateBatch), netID, SerializeUtils.Serialize(propData));
	}

	public void BroadcastPropUpdateToServer(NetworkedObject netObj, PropSyncProp prop, object? propValue, bool unreliable)
	{
		if (!netObj.IsNetworkReady) return;
		if (!netObj.Root.IsLoaded) return;

		if (!CheckPropHasAuthority(prop, netObj, NetService.LocalPeerID)) return;

		if (propValue is NetworkedObject nobj)
		{
			propValue = nobj.GetObjectRef();
			if (propValue == null)
			{
				return;
			}
		}
		string netID = netObj.NetworkedObjectID;
		byte[] data = prop.Serialize(propValue);

		if (unreliable)
		{
			RpcId(1, nameof(NetRecvPropUpdateToServerUnreliable), netID, (ushort)prop.Index, data);
		}
		else
		{
			RpcId(1, nameof(NetRecvPropUpdateToServer), netID, (ushort)prop.Index, data);
		}
	}

	[NetRpc(AuthorityMode.Any, TransferMode = TransferMode.Reliable)]
	private void NetRecvPropUpdateToServer(string netID, ushort propIndex, byte[] propValueRaw)
	{
		RecvPropUpdateToServer(RemoteSenderId, netID, propIndex, propValueRaw, false);
	}

	[NetRpc(AuthorityMode.Any, TransferMode = TransferMode.Unreliable)]
	private void NetRecvPropUpdateToServerUnreliable(string netID, ushort propIndex, byte[] propValueRaw)
	{
		RecvPropUpdateToServer(RemoteSenderId, netID, propIndex, propValueRaw, true);
	}

	private void RecvPropUpdateToServer(int peerID, string netID, ushort propIndex, byte[] propValueRaw, bool isUnreliable)
	{
		NetworkedObject? netObj = NetService.Root.GetNetObjectFromID(netID);

		if (netObj != null)
		{
			PropSyncProp? entry = PropSyncRegistry.GetProp(netObj.GetType(), propIndex);

			if (entry == null) return;

			if (CheckPropHasAuthority(entry, netObj, peerID))
			{
				netObj.RecvPropUpdate(propIndex, propValueRaw, -1);
				_batchBroadcasts.Add(new() { NetID = netObj.NetworkedObjectID, PropIndex = propIndex, PropValueRaw = propValueRaw, IsUnreliable = isUnreliable, ExcludePeer = peerID, Sequence = -1 });
			}
		}
	}

	public static bool CheckPropHasAuthority(PropSyncProp prop, NetworkedObject netObj, int peerID) =>
		CheckPropHasAuthority(prop.HasSyncVar, prop.AllowAuthorWrite, prop.ServerOnly, netObj, peerID);

	private static bool CheckPropHasAuthority(bool hasSyncVar, bool allowAuthorWrite, bool serverOnly, NetworkedObject netObj, int peerID)
	{
		bool hasAuthority = false;

		if (hasSyncVar)
		{
			if (allowAuthorWrite && netObj.NetworkAuthority == peerID)
			{
				hasAuthority = true;
			}

			if (serverOnly && peerID != 1)
			{
				hasAuthority = false;
			}
		}
		else
		{
			hasAuthority = CheckAuthority(peerID, netObj.NetPropAuthority);
		}

		return hasAuthority;
	}

	[NetRpc(AuthorityMode.Authority, TransferMode = TransferMode.Reliable, TransferChannel = 1)]
	private void NetRecvPropUpdateBatch(string netID, byte[] propDataRaw)
	{
		NetPropReplicateData[] propReplicates;
		try
		{
			propReplicates = propDataRaw is { Length: > 0 }
				? SerializeUtils.Deserialize<NetPropReplicateData[]>(propDataRaw) ?? []
				: [];
		}
		catch (Exception ex)
		{
			PT.PrintErr("Failed to deserialize prop batch for ", netID, ": ", ex);
			return;
		}
		NetworkedObject? netObj = NetService.Root.GetNetObj(netID);

		if (netObj != null)
		{
			foreach (NetPropReplicateData r in propReplicates)
			{
				netObj.RecvPropUpdate(r.Index, r.ValueRaw, r.Sequence);
			}
		}
		else
		{
			// Queue the batch until netObj exists
			if (!_pendingProps.TryGetValue(netID, out List<NetPropReplicateData>? value))
			{
				value = [];
				_pendingProps[netID] = value;
			}

			value.AddRange(propReplicates);
		}
	}

	/// Flush pending props
	public void FlushPendingProps(NetworkedObject netObj)
	{
		string netID = netObj.NetworkedObjectID;
		if (_pendingProps.TryGetValue(netID, out List<NetPropReplicateData>? queued))
		{
			foreach (NetPropReplicateData r in queued)
			{
				netObj.RecvPropUpdate(r.Index, r.ValueRaw, r.Sequence);
			}

			_pendingProps.Remove(netID);
		}
	}

	// Resolve objects that point to another object
	public void LookForResolvePending(NetworkedObject netObj)
	{
		if (!PendingRefs.Remove(netObj.NetworkedObjectID, out var refs)) return;

		foreach ((NetPropNetworkedObjectRef nref, NetworkedObject target) in refs)
		{
			try
			{
				nref.TargetProp!.SetValue(target, netObj);
			}
			catch (Exception ex)
			{
				GD.PushError(nref.TargetProp, $" set failure (id {nref.NetID}) ", ex);
			}
		}
	}

	// Broadcast Batched Props to peers
	internal void BroadcastBatchedProps()
	{
		NetService.ReplicateSync.FlushNetReplicates(true);

		if (_batchBroadcasts.Count == 0) return;
		if (NetService.NetInstance == null)
		{
			_batchBroadcasts.Clear();
			return;
		}

		var first = _batchBroadcasts[0];
		int same = 1;
		while (same < _batchBroadcasts.Count && _batchBroadcasts[same].ExcludePeer == first.ExcludePeer &&
			_batchBroadcasts[same].IsUnreliable == first.IsUnreliable) same++;
		if (same == _batchBroadcasts.Count)
		{
			SendPropGroup(_batchBroadcasts);
			_batchBroadcasts.Clear();
			return;
		}

		// Keep the first-seen order of each destination and delivery mode. Reuse the
		// lists across ticks, clearing payload references as soon as the batch is sent.
		try
		{
			foreach (var entry in _batchBroadcasts)
			{
				var key = (entry.ExcludePeer, entry.IsUnreliable);
				ref int group = ref CollectionsMarshal.GetValueRefOrAddDefault(_broadcastGroupIndices, key, out bool exists);
				if (!exists)
				{
					group = _broadcastGroupIndices.Count - 1;
					if (group == _broadcastGroups.Count) _broadcastGroups.Add([]);
				}
				_broadcastGroups[group].Add(entry);
			}

			for (int i = 0; i < _broadcastGroupIndices.Count; i++)
			{
				var group = _broadcastGroups[i];
				SendPropGroup(group);
			}
			_batchBroadcasts.Clear();
		}
		finally
		{
			for (int i = 0; i < _broadcastGroupIndices.Count; i++) _broadcastGroups[i].Clear();
			_broadcastGroupIndices.Clear();
		}
	}

	private void SendPropGroup(List<BatchBroadcastData> group)
	{
		try
		{
			BroadcastBatchPropExcludePeer(BuildPropPayload(group), group[0].IsUnreliable, group[0].ExcludePeer);
		}
		finally
		{
			Array.Clear(_propEntries, 0, Math.Min(group.Count, _propEntries.Length));
			Array.Clear(_propObjects, 0, Math.Min(_propGroups.Count, _propObjects.Length));
			_propGroups.Clear();
			if (_serializedProps.Capacity > InternalNetMsg.MaxRetainedBufferBytes) _serializedProps = new();
		}
	}

	private void BroadcastBatchPropExcludePeer(ReadOnlyMemory<BatchPropObjectData> payload, bool unreliable, int excludePeer)
	{
		if (NetService.NetInstance == null) return;
		var rpcName = unreliable ? nameof(NetRecvBatchedPropsUnreliable) : nameof(NetRecvBatchedPropsReliable);
		_serializedProps.ResetWrittenCount();
		MemoryPackSerializer.Serialize(_serializedProps, payload);
		byte[] packet = BuildBinaryRpcPacket(rpcName, _serializedProps.WrittenMemory);
		TransferMode transferMode = unreliable ? TransferMode.Unreliable : TransferMode.Reliable;

		if (excludePeer == -1)
		{
			NetService.NetInstance.BroadcastMessage(packet, transferMode);
		}
		else
		{
			NetService.NetInstance.BroadcastMessageExcept(packet, transferMode, 0, excludePeer);
		}
	}

	// Groups flat broadcast list into per-NetID objects
	private ReadOnlyMemory<BatchPropObjectData> BuildPropPayload(List<BatchBroadcastData> broadcasts)
	{
		// Each object gets a slice of the same workspace. Serialize it synchronously
		// before the next group reuses the buffer. ArraySegment has the array wire format.
		_propGroups.Clear();
		if (_propEntries.Length < broadcasts.Count)
			_propEntries = new BatchPropEntry[Math.Max(broadcasts.Count, _propEntries.Length * 2)];
		foreach (var entry in broadcasts)
		{
			ref var group = ref CollectionsMarshal.GetValueRefOrAddDefault(_propGroups, entry.NetID, out bool exists);
			if (!exists) group.Index = _propGroups.Count - 1;
			group.Count++;
		}

		if (_propObjects.Length < _propGroups.Count)
			_propObjects = new BatchPropObjectData[Math.Max(_propGroups.Count, _propObjects.Length * 2)];
		var payload = _propObjects.AsMemory(0, _propGroups.Count);
		int offset = 0;
		foreach (var (id, group) in _propGroups)
		{
			payload.Span[group.Index] = new() { NetID = id, Props = new ArraySegment<BatchPropEntry>(_propEntries, offset, group.Count) };
			offset += group.Count;
		}

		foreach (var entry in broadcasts)
		{
			ref var group = ref CollectionsMarshal.GetValueRefOrNullRef(_propGroups, entry.NetID);
			var props = payload.Span[group.Index].Props;
			props[props.Count - group.Count--] = new()
			{
				PropIndex = entry.PropIndex,
				PropValueRaw = entry.PropValueRaw,
				Sequence = entry.Sequence
			};
		}
		return payload;
	}

	[NetRpc(AuthorityMode.Authority, TransferMode = TransferMode.Reliable)]
	private void NetRecvBatchedPropsReliable(byte[] propsRaw)
	{
		NetRecvBatchedProps(propsRaw);
	}

	[NetRpc(AuthorityMode.Authority, TransferMode = TransferMode.Unreliable)]
	private void NetRecvBatchedPropsUnreliable(byte[] propsRaw)
	{
		NetRecvBatchedProps(propsRaw);
	}

	private void NetRecvBatchedProps(byte[] propsRaw)
	{
		var objects = SerializeUtils.Deserialize<BatchPropObjectData[]>(propsRaw);
		if (objects == null) return;

		foreach (var obj in objects)
		{
			NetworkedObject? netObj = NetService.Root.GetNetObjectFromID(obj.NetID);

			if (netObj == null)
			{
				// Queue for later
				if (!_pendingProps.TryGetValue(obj.NetID, out List<NetPropReplicateData>? pending))
				{
					pending = [];
					_pendingProps[obj.NetID] = pending;
				}

				pending.EnsureCapacity(pending.Count + obj.Props.Count);
				foreach (var prop in obj.Props)
				{
					pending.Add(new NetPropReplicateData
					{
						Index = prop.PropIndex,
						ValueRaw = prop.PropValueRaw,
						Sequence = prop.Sequence
					});
				}
				continue;
			}

			var entries = PropSyncRegistry.GetIndexedProps(netObj.GetType());
			foreach (var prop in obj.Props)
			{
				if (prop.PropIndex < entries.Length)
					netObj.RecvPropUpdate(entries[prop.PropIndex], prop.PropValueRaw, prop.Sequence);
			}
		}
	}

	[MemoryPackable]
	private partial struct BatchPropObjectData
	{
		public string NetID;
		public ArraySegment<BatchPropEntry> Props;
	}

	[MemoryPackable]
	private partial struct BatchPropEntry
	{
		public ushort PropIndex;
		public byte[] PropValueRaw;
		public long Sequence;
	}

	private struct BatchBroadcastData
	{
		public string NetID;
		public ushort PropIndex;
		public byte[] PropValueRaw;
		public bool IsUnreliable;
		public int ExcludePeer;
		public long Sequence;
	}
}
