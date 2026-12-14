// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Buffers;
using ZstdSharp;

namespace Polytoria.Utils.Compression;

public static class ZstdCompressionUtils
{
	public static byte[] Compress(byte[] data)
	{
		if (data == null || data.Length == 0) return [];

		using Compressor compressor = new();
		// Zstd needs a worst-case destination, but only the written prefix escapes.
		byte[] buffer = ArrayPool<byte>.Shared.Rent(Compressor.GetCompressBound(data.Length));
		try
		{
			int written = compressor.Wrap(data.AsSpan(), buffer.AsSpan());
			return buffer.AsSpan(0, written).ToArray();
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(buffer);
		}
	}

	public static byte[] Decompress(byte[] compressedData)
	{
		if (compressedData == null || compressedData.Length == 0) return [];

		using Decompressor decompressor = new();
		ulong length = Decompressor.GetDecompressedSize(compressedData.AsSpan());
		// Delegate unsupported frame sizes to the library to preserve its validation and errors.
		if (length > (ulong)Array.MaxLength) return decompressor.Unwrap(compressedData).ToArray();

		byte[] result = new byte[(int)length];
		int written = decompressor.Unwrap(compressedData.AsSpan(), result.AsSpan());
		return written == result.Length ? result : result[..written];
	}
}
