// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using MemoryPack;
using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Polytoria.Utils.DTOs;

[MemoryPackable]
public partial class BasisDto
{
	[JsonInclude] public float XX { get; set; }
	[JsonInclude] public float XY { get; set; }
	[JsonInclude] public float XZ { get; set; }
	[JsonInclude] public float YX { get; set; }
	[JsonInclude] public float YY { get; set; }
	[JsonInclude] public float YZ { get; set; }
	[JsonInclude] public float ZX { get; set; }
	[JsonInclude] public float ZY { get; set; }
	[JsonInclude] public float ZZ { get; set; }

	[MemoryPackConstructor, JsonConstructor]
	public BasisDto() { }

	public BasisDto(Basis v)
	{
		XX = v.X.X;
		XY = v.X.Y;
		XZ = v.X.Z;
		YX = v.Y.X;
		YY = v.Y.Y;
		YZ = v.Y.Z;
		ZX = v.Z.X;
		ZY = v.Z.Y;
		ZZ = v.Z.Z;
	}
	public Basis ToBasis() => new(XX, YX, ZX, XY, YY, ZY, XZ, YZ, ZZ);

	public static string ToString(Basis src)
	{
		// Limit to 4 decimals
		return string.Join(",",
			src.X.X.ToString("0.####", CultureInfo.InvariantCulture),
			src.X.Y.ToString("0.####", CultureInfo.InvariantCulture),
			src.X.Z.ToString("0.####", CultureInfo.InvariantCulture),
			src.Y.X.ToString("0.####", CultureInfo.InvariantCulture),
			src.Y.Y.ToString("0.####", CultureInfo.InvariantCulture),
			src.Y.Z.ToString("0.####", CultureInfo.InvariantCulture),
			src.Z.X.ToString("0.####", CultureInfo.InvariantCulture),
			src.Z.Y.ToString("0.####", CultureInfo.InvariantCulture),
			src.Z.Z.ToString("0.####", CultureInfo.InvariantCulture)
		);
	}

	public static Basis FromString(string src)
	{
		string[] parts = src.Split(',');
		return new Basis(
			float.Parse(parts[0], CultureInfo.InvariantCulture),
			float.Parse(parts[3], CultureInfo.InvariantCulture),
			float.Parse(parts[6], CultureInfo.InvariantCulture),
			float.Parse(parts[1], CultureInfo.InvariantCulture),
			float.Parse(parts[4], CultureInfo.InvariantCulture),
			float.Parse(parts[7], CultureInfo.InvariantCulture),
			float.Parse(parts[2], CultureInfo.InvariantCulture),
			float.Parse(parts[5], CultureInfo.InvariantCulture),
			float.Parse(parts[8], CultureInfo.InvariantCulture)
		);
	}
}

public class BasisJsonConverter : JsonConverter<Basis>
{
	public override Basis Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
	{
		if (reader.TokenType != JsonTokenType.StartArray)
		{
			throw new JsonException("Expected start of array");
		}

		reader.Read();
		float xx = reader.GetSingle();

		reader.Read();
		float xy = reader.GetSingle();

		reader.Read();
		float xz = reader.GetSingle();

		reader.Read();
		float yx = reader.GetSingle();

		reader.Read();
		float yy = reader.GetSingle();

		reader.Read();
		float yz = reader.GetSingle();

		reader.Read();
		float zx = reader.GetSingle();

		reader.Read();
		float zy = reader.GetSingle();

		reader.Read();
		float zz = reader.GetSingle();

		reader.Read();
		if (reader.TokenType != JsonTokenType.EndArray)
		{
			throw new JsonException("Expected end of array");
		}

		return new Basis(xx, yx, zx, xy, yy, zy, xz, yz, zz);
	}

	public override void Write(Utf8JsonWriter writer, Basis value, JsonSerializerOptions options)
	{
		writer.WriteStartArray();
		writer.WriteNumberValue(value.X.X);
		writer.WriteNumberValue(value.X.Y);
		writer.WriteNumberValue(value.X.Z);
		writer.WriteNumberValue(value.Y.X);
		writer.WriteNumberValue(value.Y.Y);
		writer.WriteNumberValue(value.Y.Z);
		writer.WriteNumberValue(value.Z.X);
		writer.WriteNumberValue(value.Z.Y);
		writer.WriteNumberValue(value.Z.Z);
		writer.WriteEndArray();
	}
}
