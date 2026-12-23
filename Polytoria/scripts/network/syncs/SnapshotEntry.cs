// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Utils.DTOs;
using System;
using System.Buffers.Binary;
using static Polytoria.Client.Networking.TransformPacket;

namespace Polytoria.Client.Networking;

/// <summary>
/// One movement update, shared by all peers it is queued for. Everything that does not depend on the receiver is encoded only once.
/// </summary>
internal sealed class SnapshotEntry
{
	private const float ImportantSpeed = 2f;
	private const int VelocitySize = 6;
	private const int SpinSize = 3;

	public readonly ushort Index;
	public readonly Vector3 GlobalPosition;
	public readonly uint MaxPeriod;
	public readonly bool IsUrgent;
	public readonly bool IsFast;
	public readonly bool IsImportant;

	private readonly double _time;
	private readonly Vector3 _position;
	private readonly bool _fitsCompact;
	private readonly float _spinSpeed;

	// Index, flags, time and rotation, then velocity and spin. The position goes in between
	private readonly byte[] _encoded;
	private readonly int _headSize;
	private readonly int _velocitySize;

	public SnapshotEntry(ushort index, byte[] transform, double time, bool lerp, bool rest, Vector3 velocity,
		Vector3 spin, Vector3 globalPosition, uint maxPeriod, bool urgent)
	{
		TransformPayloadDto payload = TransformPayloadDto.FromArray(transform);
		bool hasVelocity = velocity != Vector3.Zero;

		Index = index;
		GlobalPosition = globalPosition;
		MaxPeriod = maxPeriod;
		IsUrgent = urgent;
		IsFast = velocity.Length() > ImportantSpeed;
		IsImportant = !hasVelocity || IsFast;
		_time = time;
		_position = payload.Position;
		_fitsCompact = FitsCompact(_position);
		_spinSpeed = spin.Length();

		_headSize = CompactEntryBaseSize + (rest ? 8 : 4);
		_velocitySize = hasVelocity ? VelocitySize : 0;
		_encoded = new byte[_headSize + _velocitySize + SpinSize];

		Span<byte> span = _encoded;
		BinaryPrimitives.WriteUInt16LittleEndian(span, index);
		span[2] = (byte)((lerp ? LerpFlag : 0) | (rest ? RestFlag : 0) | (hasVelocity ? VelocityFlag : 0));
		if (rest)
		{
			BinaryPrimitives.WriteUInt64LittleEndian(span[CompactEntryBaseSize..], payload.RawRotation);
		}
		else
		{
			BinaryPrimitives.WriteUInt32LittleEndian(span[CompactEntryBaseSize..], UnitQuaternionDto.ToCompressed32(payload.Rotation));
		}
		if (hasVelocity)
		{
			WriteHalfVector3(span[_headSize..], velocity);
		}
		WriteSpin(span[(_headSize + _velocitySize)..], spin);
	}

	public int GetSize(Vector3 origin, uint waited)
	{
		return _headSize + (GetPositionMode(origin) == 0 ? 12 : 6) + GetTailSize(waited);
	}

	public int Write(Span<byte> span, double baseTime, uint period, uint waited, Vector3 origin)
	{
		int mode = GetPositionMode(origin);
		int periodBits = period >= 4 ? 2 : period >= 2 ? 1 : 0;

		_encoded.AsSpan(0, _headSize).CopyTo(span);
		span[2] |= (byte)((periodBits << PeriodShift) | (mode << PositionModeShift) | (NeedsSpin(waited) ? SpinFlag : 0));
		BinaryPrimitives.WriteInt16LittleEndian(span[3..], TimeOffset(_time, baseTime));

		int length = _headSize;
		if (mode == 0)
		{
			WriteVector3(span[length..], _position);
			length += 12;
		}
		else
		{
			Vector3 offset = mode == 1 ? _position - origin : _position;
			BinaryPrimitives.WriteInt16LittleEndian(span[length..], (short)Math.Round(offset.X / PositionStep));
			BinaryPrimitives.WriteInt16LittleEndian(span[(length + 2)..], (short)Math.Round(offset.Y / PositionStep));
			BinaryPrimitives.WriteInt16LittleEndian(span[(length + 4)..], (short)Math.Round(offset.Z / PositionStep));
			length += 6;
		}

		int tailSize = GetTailSize(waited);
		_encoded.AsSpan(_headSize, tailSize).CopyTo(span[length..]);
		return length + tailSize;
	}

	private int GetPositionMode(Vector3 origin)
	{
		if (FitsCompact(_position - origin)) return 1;
		return _fitsCompact ? 2 : 0;
	}

	private int GetTailSize(uint waited) => _velocitySize + (NeedsSpin(waited) ? SpinSize : 0);

	// Receivers work out slower turns from the rotations alone
	private bool NeedsSpin(uint waited) => _spinSpeed * (waited + 1) * NetworkTransformSync.TickInterval > Mathf.Pi / 2;
}
