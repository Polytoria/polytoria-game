// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Utils.DTOs;
using System;
using System.Buffers.Binary;

namespace Polytoria.Client.Networking;

internal static class TransformPacket
{
	public const int SnapshotHeaderSize = 9;
	public const int SnapshotEntrySize = 32;
	public const int CompactHeaderSize = 22;
	public const int CompactEntryBaseSize = 5;
	public const int MaxSnapshotPacketSize = 1200;
	public const int MaxUploadEntries = 1024;
	public const float PositionStep = 1f / 64;
	public const float SpinStep = 0.4f;
	public const int LerpFlag = 1;
	public const int PeriodShift = 1;
	public const int SpinFlag = 8;
	public const int RestFlag = 16;
	public const int PositionModeShift = 5;
	public const int VelocityFlag = 128;
	private const float CompactRange = short.MaxValue * PositionStep;
	private const float MaxNetVelocity = 60000;

	public static void WriteEntry(Span<byte> span, ushort index, byte[] transform, double time, double baseTime,
		byte flags, Vector3 velocity, byte writeSeq)
	{
		BinaryPrimitives.WriteUInt16LittleEndian(span, index);
		transform.CopyTo(span[2..]);
		BinaryPrimitives.WriteInt16LittleEndian(span[22..], TimeOffset(time, baseTime));
		span[24] = flags;
		WriteHalfVector3(span[25..], velocity);
		span[31] = writeSeq;
	}

	public static UploadEntry ReadEntry(ReadOnlySpan<byte> entry, double baseTime)
	{
		ushort index = BinaryPrimitives.ReadUInt16LittleEndian(entry);
		TransformPayloadDto transform = TransformPayloadDto.FromArray(entry.Slice(2, 20).ToArray());
		double time = baseTime + BinaryPrimitives.ReadInt16LittleEndian(entry[22..]) / 1000.0;
		return new(index, transform, time, entry[24], ReadHalfVector3(entry[25..]), entry[31]);
	}

	public static bool FitsCompact(Vector3 offset)
	{
		return Mathf.Abs(offset.X) < CompactRange && Mathf.Abs(offset.Y) < CompactRange && Mathf.Abs(offset.Z) < CompactRange;
	}

	public static short TimeOffset(double time, double baseTime)
	{
		return (short)Mathf.Clamp(Mathf.Round((time - baseTime) * 1000), short.MinValue, short.MaxValue);
	}

	public static void WriteVector3(Span<byte> span, Vector3 value)
	{
		BinaryPrimitives.WriteSingleLittleEndian(span, value.X);
		BinaryPrimitives.WriteSingleLittleEndian(span[4..], value.Y);
		BinaryPrimitives.WriteSingleLittleEndian(span[8..], value.Z);
	}

	public static Vector3 ReadVector3(ReadOnlySpan<byte> span)
	{
		float x = BinaryPrimitives.ReadSingleLittleEndian(span);
		float y = BinaryPrimitives.ReadSingleLittleEndian(span[4..]);
		float z = BinaryPrimitives.ReadSingleLittleEndian(span[8..]);
		return new(x, y, z);
	}

	public static void WriteHalfVector3(Span<byte> span, Vector3 value)
	{
		BinaryPrimitives.WriteHalfLittleEndian(span, (Half)Mathf.Clamp(value.X, -MaxNetVelocity, MaxNetVelocity));
		BinaryPrimitives.WriteHalfLittleEndian(span[2..], (Half)Mathf.Clamp(value.Y, -MaxNetVelocity, MaxNetVelocity));
		BinaryPrimitives.WriteHalfLittleEndian(span[4..], (Half)Mathf.Clamp(value.Z, -MaxNetVelocity, MaxNetVelocity));
	}

	public static Vector3 ReadHalfVector3(ReadOnlySpan<byte> span)
	{
		float x = (float)BinaryPrimitives.ReadHalfLittleEndian(span);
		float y = (float)BinaryPrimitives.ReadHalfLittleEndian(span[2..]);
		float z = (float)BinaryPrimitives.ReadHalfLittleEndian(span[4..]);
		return new(x, y, z);
	}

	public static void WriteSpin(Span<byte> span, Vector3 value)
	{
		span[0] = (byte)(sbyte)Mathf.Clamp(Math.Round(value.X / SpinStep), -127, 127);
		span[1] = (byte)(sbyte)Mathf.Clamp(Math.Round(value.Y / SpinStep), -127, 127);
		span[2] = (byte)(sbyte)Mathf.Clamp(Math.Round(value.Z / SpinStep), -127, 127);
	}

	public readonly record struct UploadEntry(ushort Index, TransformPayloadDto Transform, double Time, byte Flags, Vector3 Velocity, byte WriteSeq);
}
