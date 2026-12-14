// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Datamodel;
using Polytoria.Utils;
using Polytoria.Utils.DTOs;
using System;
using System.Collections.Generic;
using System.Linq;
using static Polytoria.DatamodelTest.PerformanceBenchmarks;
using static Polytoria.Client.Networking.TransformPacket;

namespace Polytoria.Datamodel
{
	public sealed partial class World
	{
		// Run client code against the in-memory send queue before the test server starts.
		internal void WithOfflineClient(Action run)
		{
			bool wasLoaded = IsLoaded, wasSynced = _clockSynced, wasServer = Network.IsServer;
			IsLoaded = _clockSynced = true;
			Network.IsServer = false;
			try { run(); }
			finally
			{
				IsLoaded = wasLoaded;
				_clockSynced = wasSynced;
				Network.IsServer = wasServer;
			}
		}
	}
}

namespace Polytoria.Client.Networking
{
	public partial class NetworkTransformSync
	{
		internal void BenchmarkSnapshots()
		{
			List<BatchTransformData> batch = new(256);
			Part[] parts = new Part[256];
			for (int i = 0; i < parts.Length; i++)
			{
				Part part = parts[i] = Root.New<Part>(Root.Environment);
				Root.RegisterNewNetworkedObject(part);
				part.Position = new Vector3(i % 16, 5, i * 3);
				string id = part.NetworkedObjectID;
				Check(AddTransformIndex(id, out _));
				byte[] data = TransformPayloadDto.ToArray(part.Position, new Quaternion(Vector3.Up, i * 0.1f));
				batch.Add(new(id, data, true, -1, Root.NetTime, false, new Vector3(3, 0, 0)));
			}
			Dynamic.FlushTransformUpdates();

			Measure("net.snapshots", 20, () =>
			{
				QueueSnapshot(batch);
				// Use a steady budget even though all ticks run within the same engine frame.
				foreach (var peer in _peerSnapshots.Values) peer.Credit = SnapshotTickBytes;
				SendSnapshots();
			});
			Check(_peerSnapshots.Count == 8);
			foreach (var peer in _peerSnapshots.Values) Check(peer.Queued.Count == 192);
			byte[] snapshot = ReadPacket(QueuedActions(NetService.NetInstance!, 1)[0]);
			Check(snapshot.Length > CompactHeaderSize && snapshot.Length <= MaxSnapshotPacketSize && snapshot[0] == _indexEpoch);
			NetRecvTransformSnapshot(snapshot[..(CompactHeaderSize - 1)]);
			NetRecvTransformSnapshot(snapshot);
			Root.WithOfflineClient(() => BenchmarkUploads(parts));
			foreach (Part part in parts) part.Delete();
		}

		private void BenchmarkUploads(Part[] parts)
		{
			var inputs = new TransformPayloadDto[32];
			for (int i = 0; i < inputs.Length; i++)
			{
				Check(parts[i].IsNetworkReady);
				inputs[i] = TransformPayloadDto.FromArray(TransformPayloadDto.ToArray(
					new Vector3(i, i + 1, i + 2), new Quaternion(Vector3.Right, i * 0.125f)));
			}

			Measure("net.upload", 100, () =>
			{
				for (int i = 0; i < inputs.Length; i++)
					SendTransformToServer(parts[i], inputs[i], true, i % 4 == 0, Vector3.Right);
				Check(_pendingServerTransforms.Count == inputs.Length);
				FlushTransformsToServer();
				Check(_pendingServerTransforms.Count == 0);
			});

			object[] actions = QueuedActions(NetService.NetInstance!, 2);
			var seen = new HashSet<int>();
			for (int j = 0; j < actions.Length; j++)
			{
				byte[] raw = ReadPacket(actions[j]);
				Check(raw.Length == SnapshotHeaderSize + (j == 0 ? 24 : 8) * SnapshotEntrySize);
				for (int offset = SnapshotHeaderSize; offset < raw.Length; offset += SnapshotEntrySize)
				{
					var entry = ReadEntry(raw.AsSpan(offset, SnapshotEntrySize), 0);
					int input = (int)entry.Transform.Position.X;
					Check(seen.Add(input) && entry.Index == _transformIndices[parts[input].NetworkedObjectID]);
					Check(entry.Transform.Position == inputs[input].Position && entry.Transform.RawRotation == inputs[input].RawRotation);
					Check(entry.Velocity == (j == 0 ? Vector3.Right : Vector3.Zero));
					Check(((entry.Flags & RestFlag) != 0) == (j != 0) && (entry.Flags & LerpFlag) != 0);
				}
			}

			// More moving objects than fit in one upload. Repeated timestamps must keep
			// their original iteration order when the pending queue spills to the next tick.
			for (int i = 0; i < 68; i++)
			{
				SendTransformToServer(parts[i], inputs[i % inputs.Length], true, false, Vector3.Right);
				string id = parts[i].NetworkedObjectID;
				_pendingServerTransforms[id] = _pendingServerTransforms[id] with { Since = i % 3 };
			}
			int perTick = (UploadBudgetBytes - SnapshotHeaderSize) / SnapshotEntrySize;
			ushort[] expected = _pendingServerTransforms.OrderBy(x => x.Value.Since).Select(x => _transformIndices[x.Key]).ToArray();
			int sent = 0;
			while (sent < expected.Length)
			{
				FlushTransformsToServer();
				byte[] raw = ReadPacket(QueuedActions(NetService.NetInstance!, 1)[0]);
				int count = Math.Min(perTick, expected.Length - sent);
				Check(raw.Length == SnapshotHeaderSize + count * SnapshotEntrySize);
				for (int i = 0; i < count; i++)
					Check(ReadEntry(raw.AsSpan(SnapshotHeaderSize + i * SnapshotEntrySize), 0).Index == expected[sent++]);
				Check(_pendingServerTransforms.Count == expected.Length - sent);
			}

			var body = parts[0];
			byte[] reliable = NewUploadBatch(0, 1);
			Vector3 target = new(8, -4, 17);
			WriteEntry(reliable.AsSpan(SnapshotHeaderSize), _transformIndices[body.NetworkedObjectID],
				TransformPayloadDto.ToArray(target, Quaternion.Identity), 0, 0, 0, Vector3.Zero, 57);
			NetRecvReliableTransforms(reliable[..^1]);
			Check(body.LocalPosition != target);
			NetRecvReliableTransforms(reliable);
			Check(body.LocalPosition == target && body.AckedServerWrite == 57);
		}
	}
}

namespace Polytoria.Networking.Synchronizers
{
	public sealed partial class NetworkPropSync
	{
		// Check the actual queued messages without starting a network worker or opening a socket.
		private void CheckBroadcasts(List<BatchBroadcastData> batch)
		{
			var expected = batch.GroupBy(p => (p.ExcludePeer, p.IsUnreliable)).ToArray();
			var actions = QueuedActions(NetService.NetInstance!, expected.Length);
			Check(actions.Length == expected.Length);
			for (int i = 0; i < expected.Length; i++)
			{
				var action = actions[i];
				var type = action.GetType();
				var (peer, unreliable) = expected[i].Key;
				Check((int)type.GetProperty("ExceptPeer")!.GetValue(action)! == peer);
				var mode = (TransferMode)type.GetProperty("TransferMode")!.GetValue(action)!;
				Check(mode == (unreliable ? TransferMode.Unreliable : TransferMode.Reliable));
				byte[] actual = ReadPacket(action);
				Check(actual.AsSpan().SequenceEqual(SerializeUtils.Serialize(BuildPropPayload([.. expected[i]]))));
			}
		}

		private void BenchmarkReceive()
		{
			Part[] replicas = new Part[256];
			for (int i = 0; i < replicas.Length; i++)
			{
				replicas[i] = Root.New<Part>(Root.Environment);
				Root.RegisterNewNetworkedObject(replicas[i]);
			}

			byte[] Packet(bool alternate, long sequence = -1)
			{
				List<BatchBroadcastData> changes = new();
				void Add(string name, object value)
				{
					var prop = PropSyncRegistry.GetProp(typeof(Part), name)!;
					var raw = prop.Serialize(value);
					foreach (Part replica in replicas)
						changes.Add(new()
						{
							NetID = replica.NetworkedObjectID,
							PropIndex = (ushort)prop.Index,
							PropValueRaw = raw,
							Sequence = sequence
						});
				}

				Add(nameof(Part.Color), alternate ? Colors.Red : Colors.Blue);
				Add(nameof(Part.Material), alternate ? Part.PartMaterialEnum.Brick : Part.PartMaterialEnum.Metal);
				Add(nameof(Part.CastShadows), alternate);
				return SerializeUtils.Serialize(BuildPropPayload(changes));
			}

			byte[] red = Packet(true), blue = Packet(false);
			int peer = NetService.LocalPeerID;
			try
			{
				NetService.LocalPeerID = 2;
				Root.WithOfflineClient(() =>
				{
					Measure("net.receiveProps", 10, () =>
					{
						NetRecvBatchedProps(red);
						NetRecvBatchedProps(blue);
					});
					foreach (Part part in replicas)
						Check(part.Color == Colors.Blue && !part.CastShadows && part.Material == Part.PartMaterialEnum.Metal);
					NetRecvBatchedProps(Packet(true, 23));
					NetRecvBatchedProps(Packet(false, 22));
					NetRecvBatchedProps(Packet(false, 23));
					foreach (Part part in replicas)
						Check(part.Color == Colors.Red && part.CastShadows && part.Material == Part.PartMaterialEnum.Brick);
				});
			}
			finally
			{
				NetService.LocalPeerID = peer;
				foreach (Part part in replicas) part.Delete();
			}
		}

		internal void BenchmarkProperties()
		{
			BenchmarkReceive();
			List<BatchBroadcastData> batch = new(2048);
			for (int prop = 0; prop < 4; prop++)
			{
				for (int obj = 0; obj < 512; obj++)
				{
					batch.Add(new()
					{
						NetID = "Object" + obj,
						PropIndex = (ushort)prop,
						PropValueRaw = BitConverter.GetBytes(prop * 512 + obj),
						IsUnreliable = obj % 3 == 0,
						ExcludePeer = obj % 4 == 0 ? 2 : -1,
						Sequence = batch.Count
					});
				}
			}

			var payload = BuildPropPayload(batch);
			byte[] packed = SerializeUtils.Serialize(payload);
			// Check the pre-optimization MemoryPack wire format, including property order.
			Check(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(packed)) ==
				"3D8322D06F6CCA75EA6CA0FA08950914567906FF8D4C952FEDC717D86D61BB3C");
			var decoded = SerializeUtils.Deserialize<BatchPropObjectData[]>(packed)!;
			Check(decoded.Length == 512);
			for (int i = 0; i < decoded.Length; i++)
			{
				var props = decoded[i].Props.AsSpan();
				Check(decoded[i].NetID == batch[i].NetID && props.Length == 4);
				for (int j = 0; j < 4; j++)
				{
					var prop = props[j];
					Check(prop.PropIndex == j && prop.Sequence == j * 512 + i);
					Check(prop.PropValueRaw.AsSpan().SequenceEqual(batch[j * 512 + i].PropValueRaw));
				}
			}

			Measure("net.groupProps", 20, () => Check(BuildPropPayload(batch).Length == 512));
			Measure("net.sendProps", 20, () =>
			{
				_batchBroadcasts.AddRange(batch);
				BroadcastBatchedProps();
				Check(_batchBroadcasts.Count == 0);
			});
			CheckBroadcasts(batch);

			for (int i = 0; i < batch.Count; i++)
			{
				var entry = batch[i];
				entry.ExcludePeer = -1;
				entry.IsUnreliable = false;
				batch[i] = entry;
			}
			Measure("net.broadcastProps", 20, () =>
			{
				_batchBroadcasts.AddRange(batch);
				BroadcastBatchedProps();
				Check(_batchBroadcasts.Count == 0);
			});
			CheckBroadcasts(batch);
		}
	}
}
