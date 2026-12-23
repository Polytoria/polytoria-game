// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using MemoryPack;
using System.Collections.Generic;

namespace Polytoria.Networking.Synchronizers;

/// <summary>
/// Collects property updates until the next flush, grouped by recipients and object.
/// Groups, objects and updates all keep the order in which they were first added, and repeated writes are not merged.
/// </summary>
public sealed class PropUpdateBatch
{
	private readonly OrderedDictionary<(int ExcludePeer, bool IsUnreliable), OrderedDictionary<string, List<BatchPropEntry>>> _groups = [];

	public bool IsEmpty => _groups.Count == 0;

	/// <param name="excludePeer">Peer that must not receive the update, or -1</param>
	public void Add(string netID, BatchPropEntry entry, bool isUnreliable, int excludePeer)
	{
		if (!_groups.TryGetValue((excludePeer, isUnreliable), out var objects))
		{
			objects = [];
			_groups.Add((excludePeer, isUnreliable), objects);
		}
		if (!objects.TryGetValue(netID, out List<BatchPropEntry>? props))
		{
			props = [];
			objects.Add(netID, props);
		}
		props.Add(entry);
	}

	public IEnumerable<(int ExcludePeer, bool IsUnreliable, BatchPropObjectData[] Payload)> GetGroups()
	{
		foreach (((int excludePeer, bool isUnreliable), var objects) in _groups)
		{
			BatchPropObjectData[] payload = new BatchPropObjectData[objects.Count];
			for (int i = 0; i < payload.Length; i++)
			{
				(string netID, List<BatchPropEntry> props) = objects.GetAt(i);
				payload[i] = new() { NetID = netID, Props = [.. props] };
			}
			yield return (excludePeer, isUnreliable, payload);
		}
	}

	public void Clear()
	{
		_groups.Clear();
	}
}

[MemoryPackable]
public partial struct BatchPropObjectData
{
	public string NetID;
	public BatchPropEntry[] Props;
}

[MemoryPackable]
public partial struct BatchPropEntry
{
	public ushort PropIndex;
	public byte[] PropValueRaw;
	public long Sequence;
}
