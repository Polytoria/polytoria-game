// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Datamodel;
using System.Collections.Generic;

namespace Polytoria.Networking.Synchronizers;

/// <summary>
/// Properties that wait for the object they refer to. A property only waits for the last reference it received.
/// </summary>
public sealed class PendingObjectRefs
{
	private readonly Dictionary<string, HashSet<(NetworkedObject Target, PropSyncProp Prop)>> _waitingByID = [];
	private readonly Dictionary<(NetworkedObject Target, PropSyncProp Prop), string> _awaitedIDs = [];

	public void Add(NetworkedObject target, PropSyncProp prop, string netID)
	{
		Cancel(target, prop);
		_awaitedIDs[(target, prop)] = netID;

		if (!_waitingByID.TryGetValue(netID, out var waiting))
		{
			waiting = [];
			_waitingByID[netID] = waiting;
		}
		waiting.Add((target, prop));
	}

	/// <summary>
	/// Stop waiting, because the property has a newer value or its object is gone
	/// </summary>
	public void Cancel(NetworkedObject target, PropSyncProp prop)
	{
		if (!_awaitedIDs.Remove((target, prop), out string? netID)) return;

		HashSet<(NetworkedObject, PropSyncProp)> waiting = _waitingByID[netID];
		waiting.Remove((target, prop));
		if (waiting.Count == 0) _waitingByID.Remove(netID);
	}

	/// <summary>
	/// Remove and return the properties that wait for this ID
	/// </summary>
	public IReadOnlyCollection<(NetworkedObject Target, PropSyncProp Prop)> Take(string netID)
	{
		if (!_waitingByID.Remove(netID, out var waiting)) return [];

		foreach (var key in waiting)
		{
			_awaitedIDs.Remove(key);
		}
		return waiting;
	}

	public void Clear()
	{
		_waitingByID.Clear();
		_awaitedIDs.Clear();
	}
}
