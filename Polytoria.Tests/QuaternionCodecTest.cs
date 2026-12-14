// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Utils.DTOs;
using System;

namespace Polytoria.Tests;

public class QuaternionCodecTest
{
	[Fact]
	public void CompressionMatchesWireFormat()
	{
		Check(Quaternion.Identity);
		Check(new Quaternion(-1, 0, 0, 0));
		Check(new Quaternion(0.5f, -0.5f, 0.5f, -0.5f));
		Check(new Quaternion(-0.5f, 0.5f, -0.5f, 0.5f));
		Check(new Quaternion(1, -1, 0, 0).Normalized());
		Check(new Quaternion(0, 0, -1, -1).Normalized());

		Random random = new(93523);
		float Component() => random.NextSingle() * 2 - 1;
		for (int i = 0; i < 10000; i++)
		{
			Check(new Quaternion(Component(), Component(), Component(), Component()).Normalized());
		}
	}

	private static void Check(Quaternion q)
	{
		ulong high = Encode(q, 20);
		uint compact = (uint)Encode(q, 10);
		Assert.Equal(high, UnitQuaternionDto.ToCompressed(q));
		Assert.Equal(compact, UnitQuaternionDto.ToCompressed32(q));
		CheckComponents(Decode(high, 20), UnitQuaternionDto.FromCompressed(high));
		CheckComponents(Decode(compact, 10), UnitQuaternionDto.FromCompressed32(compact));
	}

	private static void CheckComponents(Quaternion expected, Quaternion actual)
	{
		for (int i = 0; i < 4; i++)
		{
			Assert.Equal(BitConverter.SingleToUInt32Bits(expected[i]), BitConverter.SingleToUInt32Bits(actual[i]));
		}
	}

	// Reference implementation of the wire format, including the two reserved bits in 64-bit rotations.
	private const float Range = 0.7071067811865476f;
	private static ulong Encode(Quaternion q, int bits)
	{
		int largest = 0;
		for (int i = 1; i < 4; i++)
		{
			if (Math.Abs(q[i]) > Math.Abs(q[largest])) largest = i;
		}

		int limit = (1 << (bits - 1)) - 1;
		ulong result = (ulong)largest << (bits == 20 ? 2 : 0);
		for (int i = 0; i < 4; i++)
		{
			if (i == largest) continue;
			bool negative = (q[i] < 0) != (q[largest] < 0);
			float magnitude = limit * Math.Abs(q[i]) / Range + 0.5f;
			if (bits == 10) magnitude = Math.Min(magnitude, limit);
			result = (result << bits) | (negative ? 1UL << (bits - 1) : 0) | (ulong)magnitude;
		}

		return result;
	}

	private static Quaternion Decode(ulong data, int bits)
	{
		Quaternion q = default;
		int omitted = (int)(data >> (bits == 20 ? 62 : 30));
		uint limit = (1u << (bits - 1)) - 1;
		double sum = 0;
		for (int i = 3; i >= 0; i--)
		{
			if (i == omitted) continue;
			float magnitude = Range * (data & limit) / limit;
			q[i] = (data & (limit + 1)) == 0 ? magnitude : -magnitude;
			data >>= bits;
			sum += q[i] * q[i];
		}
		q[omitted] = (float)Math.Sqrt(Math.Max(0, 1 - sum));
		return q.Normalized();
	}
}
