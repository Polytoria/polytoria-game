// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using MemoryPack;
using Polytoria.Attributes;
using Polytoria.Networking.Synchronizers;
using Polytoria.Scripting;
#if DEBUG
using Polytoria.Shared;
#endif
using Polytoria.Utils;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace Polytoria.Datamodel.Data;

[Internal]
public partial class InternalNetMsg : IScriptObject
{
	private const int MaxKeptRpcBuffer = 1024 * 1024;

	[ThreadStatic]
	private static ArrayBufferWriter<byte>? _rpcBuffer;

	public bool BroadcastAll = false;
	public int OriginSender = 0;
	public string Target = "";
	public int TargetMethod;
	public List<byte[]> ByteArrays = [];
	public string StackTrace = "";

	public async Task AddValueAsync(object? value)
	{
		ByteArrays.Add(await NetworkPropSync.SerializePropValueAsync(value));
	}

	public void AddValue(object? value)
	{
		ByteArrays.Add(NetworkPropSync.SerializePropValue(value));
	}

	public async Task<byte[]> SerializeAsync()
	{
		InternalNetMsgPayload payload = new()
		{
			BroadcastAll = BroadcastAll,
			Target = Target,
			TargetMethod = TargetMethod,
			ByteArrays = [.. ByteArrays],
			OriginSender = OriginSender,
		};

#if DEBUG
		if (Globals.UseNetTrace)
		{
			payload.StackTrace = System.Environment.StackTrace;
		}
#endif

		using MemoryStream stream = new();
		await SerializeUtils.SerializeAsync(stream, payload);
		return stream.ToArray();
	}

	public byte[] Serialize()
	{
		InternalNetMsgPayload payload = new()
		{
			BroadcastAll = BroadcastAll,
			Target = Target,
			TargetMethod = TargetMethod,
			ByteArrays = [.. ByteArrays],
			OriginSender = OriginSender,
#if DEBUG
			StackTrace = Globals.UseNetTrace ? System.Environment.StackTrace : "",
#endif
		};

		return SerializeUtils.Serialize(payload);
	}

	/// <summary>
	/// Writes the same bytes as serializing an <see cref="InternalNetMsgPayload"/>, without a copy of each argument in between
	/// </summary>
	public static byte[] SerializeRpc(bool broadcastAll, string target, int targetMethod, ReadOnlySpan<object?> args, string stackTrace = "")
	{
		ArrayBufferWriter<byte> buffer = _rpcBuffer ??= new();
		buffer.ResetWrittenCount();

		using MemoryPackWriterOptionalState state = MemoryPackWriterOptionalStatePool.Rent(null);
		MemoryPackWriter<ArrayBufferWriter<byte>> writer = new(ref buffer, state);

		writer.WriteObjectHeader(6);
		writer.WriteUnmanaged(broadcastAll, 0);
		writer.WriteString(target);
		writer.WriteUnmanaged(targetMethod);
		writer.WriteCollectionHeader(args.Length);
		foreach (object? arg in args)
		{
			if (arg is byte[] blob)
			{
				// The argument is a serialized array itself, so there are two lengths
				writer.WriteUnmanaged(sizeof(int) + blob.Length, blob.Length);
				writer.WriteSpanWithoutLengthHeader<byte>(blob);
			}
			else
			{
				writer.WriteUnmanagedArray(NetworkPropSync.SerializePropValue(arg));
			}
		}
		writer.WriteString(stackTrace);
		writer.Flush();

		byte[] packet = buffer.WrittenSpan.ToArray();
		if (buffer.Capacity > MaxKeptRpcBuffer) _rpcBuffer = null;
		return packet;
	}

	public static async Task<InternalNetMsg> DeserializeAsync(byte[] rawdata)
	{
		using MemoryStream stream = new(rawdata);
		InternalNetMsgPayload? payload = await SerializeUtils.DeserializeAsync<InternalNetMsgPayload>(stream) ?? throw new Exception("Message is invalid");
		InternalNetMsg msg = new()
		{
			BroadcastAll = payload.BroadcastAll,
			Target = payload.Target,
			TargetMethod = payload.TargetMethod,
			ByteArrays = [.. payload.ByteArrays],
			OriginSender = payload.OriginSender,
#if DEBUG
			StackTrace = payload.StackTrace
#endif
		};
		return msg;
	}

	public static InternalNetMsg Deserialize(byte[] rawdata)
	{
		InternalNetMsgPayload payload = SerializeUtils.Deserialize<InternalNetMsgPayload>(rawdata) ?? throw new Exception("Message is invalid");

		return new InternalNetMsg()
		{
			BroadcastAll = payload.BroadcastAll,
			Target = payload.Target,
			TargetMethod = payload.TargetMethod,
			ByteArrays = [.. payload.ByteArrays],
			OriginSender = payload.OriginSender,
#if DEBUG
			StackTrace = payload.StackTrace
#endif
		};
	}

	[MemoryPackable]
	public partial class InternalNetMsgPayload
	{
		public bool BroadcastAll = false;
		public int OriginSender = 0;
		public string Target = "";
		public int TargetMethod;
		public byte[][] ByteArrays = [];
		public string StackTrace = "";
	}
}
