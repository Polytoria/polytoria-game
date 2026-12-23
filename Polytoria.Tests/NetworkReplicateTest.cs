// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Datamodel;
using Polytoria.Networking.Synchronizers;
using Polytoria.Shared;
using Polytoria.Utils;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace Polytoria.Tests;

public class NetworkReplicateTest : WorldTest
{

	[Fact]
	public void PropUpdateBatch_KeepsFirstSeenOrderAndRepeatedWrites()
	{
		Random random = new(1);
		int[] excludePeers = [-1, 2, 3];

		for (int round = 0; round < 50; round++)
		{
			PropUpdateBatch batch = new();
			List<(string NetID, BatchPropEntry Entry, bool IsUnreliable, int ExcludePeer)> updates = [];

			for (int i = random.Next(200); i > 0; i--)
			{
				byte[] raw = new byte[random.Next(5)];
				random.NextBytes(raw);
				BatchPropEntry entry = new() { PropIndex = (ushort)random.Next(4), PropValueRaw = raw, Sequence = i };
				(string, BatchPropEntry, bool, int) update = ($"id{random.Next(20)}", entry, random.Next(3) == 0, excludePeers[random.Next(3)]);

				updates.Add(update);
				batch.Add(update.Item1, update.Item2, update.Item3, update.Item4);
			}

			var expected = updates.GroupBy(u => (u.ExcludePeer, u.IsUnreliable)).Select(group => (
				group.Key,
				SerializeUtils.Serialize<BatchPropObjectData[]>([.. group.GroupBy(u => u.NetID).Select(o => new BatchPropObjectData()
				{
					NetID = o.Key,
					Props = [.. o.Select(u => u.Entry)]
				})])));
			var actual = batch.GetGroups().Select(group => ((group.ExcludePeer, group.IsUnreliable), SerializeUtils.Serialize(group.Payload)));

			Assert.Equal(expected, actual);
			Assert.Equal(updates.Count == 0, batch.IsEmpty);
		}
	}

	[Fact]
	public void PropUpdateBatch_ClearRemovesEverything()
	{
		PropUpdateBatch batch = new();
		batch.Add("a", new() { PropValueRaw = [] }, false, -1);

		batch.Clear();

		Assert.True(batch.IsEmpty);
		Assert.Empty(batch.GetGroups());
	}

	[Fact]
	public void PendingObjectRefs_OnlyWaitForTheLastReference()
	{
		PendingObjectRefs refs = new();
		Part first = World.New<Part>();
		Part second = World.New<Part>();
		PropSyncProp prop = NewProp();

		refs.Add(first, prop, "a");
		refs.Add(second, prop, "a");
		refs.Add(first, prop, "b");

		Assert.Equal([(second, prop)], refs.Take("a"));
		Assert.Equal([(first, prop)], refs.Take("b"));
		Assert.Empty(refs.Take("a"));
	}

	[Fact]
	public void PendingObjectRefs_CancelOnlyAffectsTheProperty()
	{
		PendingObjectRefs refs = new();
		Part part = World.New<Part>();
		PropSyncProp canceled = NewProp();
		PropSyncProp kept = NewProp();

		refs.Add(part, canceled, "a");
		refs.Add(part, kept, "a");
		refs.Cancel(part, canceled);
		refs.Cancel(part, canceled);

		Assert.Equal([(part, kept)], refs.Take("a"));

		// Taken references are not waiting anymore, so this must not touch the new one
		refs.Add(part, canceled, "a");
		refs.Cancel(part, kept);
		Assert.Equal([(part, canceled)], refs.Take("a"));
	}

	[Fact]
	public void SetProperty_NotifiesChange()
	{
		AssertNotifies(World.New<UIAspectRatioRestraint>(), nameof(UIAspectRatioRestraint.AspectRatio), r => r.AspectRatio = 2);
		AssertNotifies(World.New<Seat>(), nameof(Seat.Occupant), s => s.Occupant = World.New<NPC>());
		AssertNotifies(World.New<NPC>(), nameof(NPC.MoveTarget), n => n.MoveTarget = World.New<Part>());
		AssertNotifies(World.New<BodyRotation>(), nameof(BodyRotation.TargetRotation), b => b.SetQuaternion(new(0, 1, 0, 0)));
		AssertNotifies(World.CoreUI, nameof(World.CoreUI.ChatBubbleRenderDistance), c => c.ChatBubbleRenderDistance = 90);
		AssertNotifies(World.Capture, nameof(World.Capture.CanCapture), c => c.CanCapture = false);
	}

	private static void AssertNotifies<T>(T obj, string property, Action<T> change) where T : NetworkedObject
	{
		List<string> changed = [];
		obj.PropertyChanged.Connect((object name) => changed.Add((string)name));

		change(obj);

		Assert.Equal([property], changed);
	}

	// Only compared by reference
	private static PropSyncProp NewProp()
	{
		return (PropSyncProp)RuntimeHelpers.GetUninitializedObject(typeof(PropSyncProp));
	}
}
