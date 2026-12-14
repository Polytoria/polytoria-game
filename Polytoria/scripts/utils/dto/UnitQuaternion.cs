// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using MemoryPack;
using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Polytoria.Utils.DTOs;

[MemoryPackable]
public partial class UnitQuaternionDto
{
	[JsonInclude] public ulong Rotation { get; set; }

	// Constant used for compression.
	static readonly float _oneSqrtTwo = (float)(1.0f / Math.Sqrt(2.0f));

	[MemoryPackConstructor, JsonConstructor]
	public UnitQuaternionDto() { }
	public UnitQuaternionDto(Quaternion v) { Rotation = ToCompressed(v); }

	public Quaternion ToQuaternion() => FromCompressed(Rotation);

	public static string ToString(Quaternion src) => $"{ToCompressed(src)}";
	public static Quaternion FromString(string src) => FromCompressed(Convert.ToUInt32(src));

	// The largest component is implicit. Preserve the first component on ties and
	// the original component order for the three signed magnitudes on the wire.
	private static int Split(Quaternion q, out bool negate, out float a, out float b, out float c)
	{
		int index = 0;
		float largest = q.X;
		if (MathF.Abs(q.Y) > MathF.Abs(largest)) { largest = q.Y; index = 1; }
		if (MathF.Abs(q.Z) > MathF.Abs(largest)) { largest = q.Z; index = 2; }
		if (MathF.Abs(q.W) > MathF.Abs(largest)) { largest = q.W; index = 3; }
		negate = largest < 0;
		a = index == 0 ? q.Y : q.X;
		b = index <= 1 ? q.Z : q.Y;
		c = index <= 2 ? q.W : q.Z;
		return index;
	}

	public static ulong ToCompressed(Quaternion src)
	{
		int index = Split(src, out bool negate, out float a, out float b, out float c);
		return ((ulong)index << 62) | (Pack20(a, negate) << 40) | (Pack20(b, negate) << 20) | Pack20(c, negate);
	}

	private static ulong Pack20(float value, bool negate)
	{
		ulong sign = (value < 0) != negate ? 1UL << 19 : 0;
		return sign | (ulong)(524287 * MathF.Abs(value) / _oneSqrtTwo + 0.5f);
	}

	public static uint ToCompressed32(Quaternion src)
	{
		int index = Split(src, out bool negate, out float a, out float b, out float c);
		return ((uint)index << 30) | (Pack10(a, negate) << 20) | (Pack10(b, negate) << 10) | Pack10(c, negate);
	}

	private static uint Pack10(float value, bool negate)
	{
		uint sign = (value < 0) != negate ? 1u << 9 : 0;
		return sign | (uint)MathF.Min(511 * MathF.Abs(value) / _oneSqrtTwo + 0.5f, 511);
	}

	public static Quaternion FromCompressed32(uint src) =>
		Reconstruct((int)(src >> 30), Unpack10(src >> 20), Unpack10(src >> 10), Unpack10(src));

	private static float Unpack10(uint bits)
	{
		float value = _oneSqrtTwo * (bits & 511) / 511;
		return (bits & (1u << 9)) != 0 ? -value : value;
	}

	public static Quaternion FromCompressed(ulong src) =>
		Reconstruct((int)(src >> 62), Unpack20(src >> 40), Unpack20(src >> 20), Unpack20(src));

	private static float Unpack20(ulong bits)
	{
		float value = _oneSqrtTwo * (bits & 524287) / 524287;
		return (bits & (1UL << 19)) != 0 ? -value : value;
	}

	private static Quaternion Reconstruct(int index, float a, float b, float c)
	{
		// Float products are accumulated in double precision, low bits first.
		double sumSquares = (double)(c * c) + b * b + a * a;
		float largest = (float)Math.Sqrt(Math.Max(0, 1 - sumSquares));
		Quaternion result = index switch
		{
			0 => new(largest, a, b, c),
			1 => new(a, largest, b, c),
			2 => new(a, b, largest, c),
			_ => new(a, b, c, largest)
		};
		float inverseLength = 1f / MathF.Sqrt(result.X * result.X + result.Y * result.Y + result.Z * result.Z + result.W * result.W);
		return new(result.X * inverseLength, result.Y * inverseLength, result.Z * inverseLength, result.W * inverseLength);
	}
}

public class UnitQuaternionJsonConverter : JsonConverter<Quaternion>
{
	public override Quaternion Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
	{
		if (reader.TokenType != JsonTokenType.StartArray)
		{
			throw new JsonException("Expected start of array");
		}

		reader.Read();
		uint compressed = reader.GetUInt32();

		reader.Read();
		if (reader.TokenType != JsonTokenType.EndArray)
		{
			throw new JsonException("Expected end of array");
		}

		return UnitQuaternionDto.FromCompressed(compressed);
	}

	public override void Write(Utf8JsonWriter writer, Quaternion value, JsonSerializerOptions options)
	{
		ulong compressed = UnitQuaternionDto.ToCompressed(value);
		writer.WriteStartArray();
		writer.WriteNumberValue(compressed);
		writer.WriteEndArray();
	}
}
