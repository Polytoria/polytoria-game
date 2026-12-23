// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using System;
using System.Collections.Generic;

namespace Polytoria.Client.Networking;

/// <summary>
/// Movement updates waiting for one peer, and how often that peer gets each object
/// </summary>
internal sealed class PeerSnapshot(int credit)
{
	private const float NearDistance = 256;
	private const float MidDistance = 512;
	private const float TierHysteresis = 0.1f;
	private const uint MaxWaitTicks = 10;
	private const float ImportantPriority = 100f;
	private const float UrgentPriority = 10000f;
	private const int FreePlace = -1;

	public int Credit = credit;

	// Transform indices in sending order. Places of sent entries are reused, so that the order of the others stays
	private readonly List<int> _queue = [];
	private readonly Stack<int> _freePlaces = new();
	private Slot[] _slots = [];

	public bool HasQueued => _queue.Count > _freePlaces.Count;

	public void Queue(SnapshotEntry entry, uint tick)
	{
		if (entry.Index >= _slots.Length)
		{
			Array.Resize(ref _slots, Math.Max(entry.Index + 1, _slots.Length * 2));
		}

		ref Slot slot = ref _slots[entry.Index];
		if (slot.Entry == null)
		{
			if (_freePlaces.TryPop(out int place))
			{
				_queue[place] = entry.Index;
			}
			else
			{
				place = _queue.Count;
				_queue.Add(entry.Index);
			}
			slot.Place = place;
			slot.Since = tick;
		}
		else if (slot.Entry.IsUrgent && !entry.IsUrgent)
		{
			return;
		}
		slot.Entry = entry;
	}

	public void Drop(ushort index)
	{
		if (index >= _slots.Length) return;
		ref Slot slot = ref _slots[index];
		if (slot.Entry == null) return;
		slot.Entry = null;
		_queue[slot.Place] = FreePlace;
		_freePlaces.Push(slot.Place);
	}

	public void Forget(ushort index)
	{
		if (index >= _slots.Length) return;
		Drop(index);
		_slots[index] = default;
	}

	public void MarkSent(SnapshotEntry entry)
	{
		Drop(entry.Index);
		_slots[entry.Index].WasFast = entry.IsFast;
	}

	/// <summary>
	/// Adds everything that should be sent this tick to the list and returns its size in bytes
	/// </summary>
	public int CollectDue(List<DueEntry> due, uint tick, Vector3? focus, PeerView? view)
	{
		Vector3 origin = focus ?? Vector3.Zero;
		int bytes = 0;
		foreach (int index in _queue)
		{
			if (index == FreePlace) continue;
			ref Slot slot = ref _slots[index];
			SnapshotEntry entry = slot.Entry!;

			uint period = 4;
			if (focus != null)
			{
				slot.Period = (byte)NextPeriod(slot.Period, entry.GlobalPosition.DistanceTo(origin), entry.IsFast);
				period = Math.Min(slot.Period, entry.MaxPeriod);
			}
			uint waited = tick - slot.Since;
			if (!entry.IsUrgent && waited <= period && (tick + entry.Index) % period != 0) continue;

			float priority;
			if (entry.IsUrgent)
			{
				priority = UrgentPriority * (waited + 1);
			}
			else
			{
				bool important = entry.IsImportant || slot.WasFast || waited >= MaxWaitTicks;
				priority = (float)Math.Max(waited, 1) / period * (important ? ImportantPriority : 1f);
			}
			if (view is PeerView seen && waited < MaxWaitTicks) priority *= seen.Relevance(entry.GlobalPosition);

			int size = entry.GetSize(origin, waited);
			due.Add(new(entry, period, waited, priority, size));
			bytes += size;
		}
		return bytes;
	}

	private static uint NextPeriod(uint current, float distance, bool moving)
	{
		if (current == 0) return PeriodFor(distance);

		uint closer = PeriodFor(distance / (1 + TierHysteresis));
		uint farther = PeriodFor(distance / (1 - TierHysteresis));
		uint period = Math.Clamp(current, closer, farther);
		return moving && period > current ? current : period;
	}

	private static uint PeriodFor(float distance) => distance < NearDistance ? 1u : distance < MidDistance ? 2u : 4u;

	// Period and WasFast outlive the queued entry
	private struct Slot
	{
		public SnapshotEntry? Entry;
		public int Place;
		public uint Since;
		public byte Period;
		public bool WasFast;
	}
}

internal readonly record struct DueEntry(SnapshotEntry Entry, uint Period, uint Waited, float Priority, int Size);

internal readonly record struct PeerView(Vector3 Origin, Vector3 Forward, double Time)
{
	private const float ViewCos = 0.3f;
	private const float ViewNear = 100;
	private const float BehindWeight = 0.25f;
	private const float MinRelevance = 0.05f;

	public float Relevance(Vector3 position)
	{
		Vector3 offset = position - Origin;
		float distance = offset.Length();
		if (distance < 0.001f) return 1;
		float facing = offset.Dot(Forward) / distance > ViewCos ? 1 : BehindWeight;
		return Mathf.Max(facing * Mathf.Min(1, ViewNear / distance), MinRelevance);
	}
}
