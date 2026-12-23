// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Client.Networking;
using Polytoria.Datamodel;
using Polytoria.Shared;
using Polytoria.Utils.DTOs;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace Polytoria.Tests;

public class NetworkTransformTest : WorldTest
{
	private const int BurstBytes = 35840;
	private readonly System.Random _random = new(7);

	[Fact]
	public void SnapshotEntry_KeepsWireFormat()
	{
		float[] ranges = [10, 400, 5000, 1e7f];
		byte[] actual = new byte[64];
		int[] sizes = new int[64];

		for (int i = 0; i < 50000; i++)
		{
			ushort index = (ushort)_random.Next(ushort.MaxValue);
			byte[] transform = TransformPayloadDto.ToArray(RandomVector(ranges[i % ranges.Length]), RandomRotation());
			Vector3 origin = RandomVector(ranges[_random.Next(ranges.Length)]);
			Vector3 velocity = _random.Next(3) == 0 ? Vector3.Zero : RandomVector(100);
			Vector3 spin = _random.Next(3) == 0 ? Vector3.Zero : RandomVector(40);
			bool lerp = _random.Next(2) == 0;
			bool rest = _random.Next(4) == 0;
			uint period = 1u << _random.Next(3);
			uint waited = (uint)_random.Next(12);
			double baseTime = _random.NextDouble() * 10000;
			double time = baseTime - _random.NextDouble() * 40;

			SnapshotEntry entry = new(index, transform, time, lerp, rest, velocity, spin, Vector3.Zero, 4, false);
			byte[] expected = Encode(index, transform, time, baseTime, lerp, rest, period, waited, velocity, spin, origin);
			int length = entry.Write(actual, baseTime, period, waited, origin);

			Assert.Equal(expected, actual[..length]);
			Assert.Equal(length, entry.GetSize(origin, waited));
			sizes[length]++;
		}

		Assert.True(sizes[15] > 0 && sizes[34] > 0);
	}

	[Fact]
	public void PeerSnapshot_NewerUpdateReplacesQueuedOne_ButKeepsItsWaitingTime()
	{
		PeerSnapshot peer = new(BurstBytes);
		peer.Queue(CreateEntry(3), 10);
		SnapshotEntry newer = CreateEntry(3);
		peer.Queue(newer, 12);

		DueEntry due = Assert.Single(CollectDue(peer, 16, Vector3.Zero));
		Assert.Same(newer, due.Entry);
		Assert.Equal(6u, due.Waited);
	}

	[Fact]
	public void PeerSnapshot_UrgentUpdateIsNotReplacedByOrdinaryOne()
	{
		PeerSnapshot peer = new(BurstBytes);
		SnapshotEntry urgent = CreateEntry(3, urgent: true);
		peer.Queue(urgent, 10);
		peer.Queue(CreateEntry(3), 11);
		Assert.Same(urgent, Assert.Single(CollectDue(peer, 12, Vector3.Zero)).Entry);

		SnapshotEntry newerUrgent = CreateEntry(3, urgent: true);
		peer.Queue(newerUrgent, 12);
		Assert.Same(newerUrgent, Assert.Single(CollectDue(peer, 13, Vector3.Zero)).Entry);
	}

	[Fact]
	public void PeerSnapshot_DroppedAndSentUpdatesLeaveTheQueue()
	{
		PeerSnapshot peer = new(BurstBytes);
		for (ushort i = 0; i < 4; i++) peer.Queue(CreateEntry(i), 1);
		List<DueEntry> due = CollectDue(peer, 2, Vector3.Zero);

		peer.MarkSent(due[0].Entry);
		peer.Drop(2);
		peer.Drop(2);
		peer.Drop(500);
		Assert.Equal([1, 3], CollectDue(peer, 2, Vector3.Zero).ConvertAll(d => (int)d.Entry.Index));

		peer.Forget(1);
		peer.Forget(3);
		Assert.False(peer.HasQueued);

		peer.Queue(CreateEntry(1), 3);
		Assert.True(peer.HasQueued);
		Assert.Single(CollectDue(peer, 4, Vector3.Zero));
	}

	[Fact]
	public void PeerSnapshot_PeriodSurvivesSendingUntilTheObjectIsForgotten()
	{
		PeerSnapshot peer = new(BurstBytes);
		Assert.Equal(1u, PeriodAt(peer, 250));
		Assert.Equal(1u, PeriodAt(peer, 270));
		Assert.Equal(2u, PeriodAt(peer, 300));
		Assert.Equal(2u, PeriodAt(peer, 250));

		// Fast objects never drop to a lower rate
		Assert.Equal(2u, PeriodAt(peer, 2000, speed: 20));
		Assert.Equal(4u, PeriodAt(peer, 2000));

		peer.Forget(8);
		Assert.Equal(2u, PeriodAt(peer, 270));
	}

	[Fact]
	public void PeerSnapshot_WithoutFocusEverythingGetsTheLowestRate()
	{
		PeerSnapshot peer = new(BurstBytes);
		peer.Queue(CreateEntry(1), 0);
		Assert.Empty(CollectDue(peer, 1, null));
		Assert.Empty(CollectDue(peer, 2, null));
		Assert.Equal(4u, Assert.Single(CollectDue(peer, 3, null)).Period);
	}

	[Fact]
	public void HasChangedForNetworkSync_ChecksDistanceAndRotation()
	{
		SyncProbe probe = new();
		Transform3D start = new(new Basis(RandomRotation()).ScaledLocal(new(2, 3, 4)), new(10, 20, 30));

		Assert.False(probe.HasChanged(start, start));
		Assert.False(probe.HasChanged(start, start.Translated(new(0.04f, 0, 0))));
		Assert.True(probe.HasChanged(start, start.Translated(new(0.06f, 0, 0))));
		Assert.False(probe.HasChanged(start, new(start.Basis.Rotated(Vector3.Up, Mathf.DegToRad(0.5f)), start.Origin)));
		Assert.True(probe.HasChanged(start, new(start.Basis.Rotated(Vector3.Up, Mathf.DegToRad(1.5f)), start.Origin)));
	}

	[Fact]
	public void InvokeTransformChanged_ComparesAgainstTheStateAfterASkippedParentMove()
	{
		Model parent = World.New<Model>(World.Environment);
		Model child = World.New<Model>(parent);
		parent.Root = World;
		child.Root = World;
		Transform3D start = Transform3D.Identity;
		Transform3D turned = new(new Basis(Vector3.Up, 1), Vector3.Zero);

		// Without listeners the parent's move only marks the child, which has no node to read a transform from here
		child.InvokeTransformChanged(start, start.Translated(Vector3.Up));
		parent.InvokeTransformChanged(start, turned);

		List<string> changes = [];
		child.PropertyChanged.Connect(changes.Add);
		child.InvokeTransformChanged(turned, turned.Translated(Vector3.Right));
		Assert.Equal(["Position", "LocalPosition"], changes);

		changes.Clear();
		child.InvokeTransformChanged(turned.Translated(Vector3.Right), start.Translated(Vector3.Right));
		Assert.Equal(["Rotation", "LocalRotation", "Quaternion", "LocalQuaternion"], changes);
	}

	private static SnapshotEntry CreateEntry(ushort index, bool urgent = false, Vector3 position = default, float speed = 0)
	{
		return new(index, TransformPayloadDto.ToArray(position, Quaternion.Identity), 0, true, false, new(speed, 0, 0),
			Vector3.Zero, position, 4, urgent);
	}

	private static List<DueEntry> CollectDue(PeerSnapshot peer, uint tick, Vector3? focus)
	{
		List<DueEntry> due = [];
		peer.CollectDue(due, tick, focus, null);
		return due;
	}

	private static uint PeriodAt(PeerSnapshot peer, float distance, float speed = 0)
	{
		// Index 8 is due at tick 8 for every period
		peer.Queue(CreateEntry(8, position: new(distance, 0, 0), speed: speed), 7);
		DueEntry due = Assert.Single(CollectDue(peer, 8, Vector3.Zero));
		peer.MarkSent(due.Entry);
		return due.Period;
	}

	private Vector3 RandomVector(float range)
	{
		return new(RandomFloat(range), RandomFloat(range), RandomFloat(range));
	}

	private float RandomFloat(float range) => (_random.NextSingle() * 2 - 1) * range;

	private Quaternion RandomRotation()
	{
		return new Quaternion(RandomFloat(1), RandomFloat(1), RandomFloat(1), RandomFloat(1) + 1.1f).Normalized();
	}

	/// <summary>
	/// Straightforward encoder for the format that NetRecvTransformSnapshot reads
	/// </summary>
	private static byte[] Encode(ushort index, byte[] transform, double time, double baseTime, bool lerp, bool rest, uint period,
		uint waited, Vector3 velocity, Vector3 spin, Vector3 origin)
	{
		TransformPayloadDto payload = new(transform);
		Vector3 position = payload.Position;
		int mode = Fits(position - origin) ? 1 : Fits(position) ? 2 : 0;
		bool hasVelocity = velocity != Vector3.Zero;
		bool hasSpin = spin.Length() * (waited + 1) * 0.05 > Mathf.Pi / 2;

		List<byte> bytes = [];
		Add(2, span => BinaryPrimitives.WriteUInt16LittleEndian(span, index));
		bytes.Add((byte)((lerp ? 1 : 0) | (int)Math.Log2(period) << 1 | (hasSpin ? 8 : 0) | (rest ? 16 : 0) | mode << 5 | (hasVelocity ? 128 : 0)));
		Add(2, span => BinaryPrimitives.WriteInt16LittleEndian(span,
			(short)Math.Clamp(Math.Round((time - baseTime) * 1000), short.MinValue, short.MaxValue)));
		if (rest) bytes.AddRange(transform[12..]);
		else Add(4, span => BinaryPrimitives.WriteUInt32LittleEndian(span, UnitQuaternionDto.ToCompressed32(payload.Rotation)));
		if (mode == 0) bytes.AddRange(transform[..12]);
		for (int axis = 0; axis < 3 && mode != 0; axis++)
		{
			float offset = (mode == 1 ? position - origin : position)[axis];
			Add(2, span => BinaryPrimitives.WriteInt16LittleEndian(span, (short)Math.Round(offset * 64)));
		}
		for (int axis = 0; axis < 3 && hasVelocity; axis++)
		{
			float speed = velocity[axis];
			Add(2, span => BinaryPrimitives.WriteHalfLittleEndian(span, (Half)speed));
		}
		for (int axis = 0; axis < 3 && hasSpin; axis++)
		{
			bytes.Add((byte)(sbyte)Math.Clamp(Math.Round(spin[axis] / 0.4f), -127, 127));
		}
		return [.. bytes];

		static bool Fits(Vector3 v) => Math.Max(Math.Abs(v.X), Math.Max(Math.Abs(v.Y), Math.Abs(v.Z))) < short.MaxValue / 64f;

		void Add(int size, SpanAction write)
		{
			byte[] value = new byte[size];
			write(value);
			bytes.AddRange(value);
		}
	}

	private delegate void SpanAction(Span<byte> span);

	private sealed class SyncProbe : Dynamic
	{
		public bool HasChanged(Transform3D a, Transform3D b) => HasChangedForNetworkSync(a, b);
	}
}
