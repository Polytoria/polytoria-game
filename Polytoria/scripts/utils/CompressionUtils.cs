// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Buffers;
using ZstdSharp;

namespace Polytoria.Utils.Compression;

public static class ZstdCompressionUtils
{
	// Larger buffers are not rented, the shared pool would hold on to them
	private const int MaxRentedSize = 1024 * 1024;

	[ThreadStatic]
	private static Compressor? _compressor;
	[ThreadStatic]
	private static Decompressor? _decompressor;

	public static byte[] Compress(byte[] data)
	{
		if (data == null || data.Length == 0) return [];

		_compressor ??= new();

		int bound = Compressor.GetCompressBound(data.Length);
		if (bound > MaxRentedSize) return _compressor.Wrap(data).ToArray();

		byte[] buffer = ArrayPool<byte>.Shared.Rent(bound);
		try
		{
			int written = _compressor.Wrap(data, buffer);
			return buffer[..written];
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(buffer);
		}
	}

	public static byte[] Decompress(byte[] compressedData)
	{
		if (compressedData == null || compressedData.Length == 0) return [];

		_decompressor ??= new();

		byte[] result = new byte[checked((int)Decompressor.GetDecompressedSize(compressedData))];
		int written = _decompressor.Unwrap(compressedData, result);
		return written == result.Length ? result : result[..written];
	}
}
