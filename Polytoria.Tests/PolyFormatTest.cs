// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Formats;
using Polytoria.Utils.DTOs;
using Polytoria.Utils.Compression;
using System;
using System.Buffers;
using System.Text;
using System.Text.Json;
using ZstdSharp;

namespace Polytoria.Tests;

public class PolyFormatTest
{
	[Theory]
	[InlineData(1)]
	[InlineData(257)]
	[InlineData(262144)]
	public void CompressionMatchesOriginalAndOwnsItsResults(int length)
	{
		byte[] source = new byte[length];
		new Random(818).NextBytes(source);
		using Compressor compressor = new();
		byte[] reference = compressor.Wrap(source).ToArray();
		byte[] compressed = ZstdCompressionUtils.Compress(source);
		byte[] decoded = ZstdCompressionUtils.Decompress(compressed);
		byte[] repeats = new byte[length];
		Assert.Equal(repeats, ZstdCompressionUtils.Decompress(ZstdCompressionUtils.Compress(repeats)));
		Assert.True(reference.AsSpan().SequenceEqual(compressed));
		Assert.True(source.AsSpan().SequenceEqual(decoded));
	}

	[Fact]
	public void EmptyAndTruncatedFrames()
	{
		Assert.Empty(ZstdCompressionUtils.Compress([]));
		Assert.Empty(ZstdCompressionUtils.Decompress([]));
		byte[] compressed = ZstdCompressionUtils.Compress(new byte[256]);
		Assert.ThrowsAny<ZstdException>(() => ZstdCompressionUtils.Decompress(compressed[..^1]));
	}

	[Fact]
	public void PropertyMapsPreserveOrderNullsAndNestedValues()
	{
		byte[] json = """
			{"Objects":[{"Name":"Root","Properties":{"A":1,"B":null,"名":[2,{"child":"leaf"}],"A":4},
			 "Children":[{"Name":"Nested","Properties":{"Enabled":true}}]}]}
			"""u8.ToArray();
		var obj = Assert.Single(PolyFormat.ReadRootDataBytes(json).Objects);
		Array.Clear(json);
		Assert.Equal(["A", "B", "名"], obj.Properties.Keys);
		Assert.Equal(4, Assert.IsType<JsonElement>(obj.Properties["A"]).GetInt32());
		Assert.Null(obj.Properties["B"]);
		var array = Assert.IsType<JsonElement>(obj.Properties["名"]);
		Assert.Equal("leaf", array[1].GetProperty("child").GetString());
		Assert.True(Assert.IsType<JsonElement>(Assert.Single(obj.Children).Properties["Enabled"]).GetBoolean());
		Assert.Throws<JsonException>(() => PolyFormat.ReadRootDataBytes("""{"Objects":[{"Properties":[]}]}"""u8.ToArray()));
	}

	[Fact]
	public void JsonColorsMatchGodotIncludingRoundingAndHdr()
	{
		var converter = new ColorJsonConverter();
		var buffer = new ArrayBufferWriter<byte>();
		using var writer = new Utf8JsonWriter(buffer);
		void Check(Color color)
		{
			writer.Reset();
			buffer.ResetWrittenCount();
			converter.Write(writer, color, JsonSerializerOptions.Default);
			writer.Flush();
			Assert.Equal("\"" + color.ToHtml() + "\"", Encoding.UTF8.GetString(buffer.WrittenSpan));
		}
		Check(new Color(-0.2f, 0.5f, 1.5f, 2));
		Check(new Color(0, 0, 0, 0));
		Check(new Color(1, 1, 1, 1));
		for (int i = 0; i < 255; i++)
			Check(new Color((i + 0.5f) / 255, i / 255f, 1 - i / 255f, 0.5f));
		var rng = new Random(710);
		for (int i = 0; i < 1000; i++)
			Check(new Color(rng.NextSingle(), rng.NextSingle(), rng.NextSingle(), rng.NextSingle()));
	}

	[Fact]
	public void JsonScalarsKeepTheirDeclaredTypes()
	{
		using var doc = JsonDocument.Parse("""[true, false, -123, 4294967295, 0.125, "text", "Infinity", null]""");
		var values = doc.RootElement;
		static T Read<T>(JsonElement e) => Assert.IsType<T>(PolyFormat.DeserializePropValue(e, typeof(T)));
		Assert.True(Read<bool>(values[0]));
		Assert.False(Read<bool>(values[1]));
		Assert.Equal(-123, Read<int>(values[2]));
		Assert.Equal(uint.MaxValue, Read<uint>(values[3]));
		Assert.Equal(0.125f, Read<float>(values[4]));
		Assert.Equal(0.125d, Read<double>(values[4]));
		Assert.Equal("text", Read<string>(values[5]));
		Assert.Equal(float.PositiveInfinity, Read<float>(values[6]));
		Assert.Null(PolyFormat.DeserializePropValue(values[7], typeof(string)));
	}
}
