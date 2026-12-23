// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Datamodel;
using Polytoria.Datamodel.Data;
using Polytoria.Shared;
using Polytoria.Utils;
using Polytoria.Utils.Compression;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using ZstdSharp;

namespace Polytoria.Tests;

public class NetworkCoreTest() : WorldTest(rooted: true)
{

	private static byte[] MakeData(int length)
	{
		Random random = new(length);
		byte[] data = new byte[length];
		for (int i = 0; i < length; i++)
		{
			data[i] = (byte)random.Next(8);
		}
		return data;
	}

	[Theory]
	[InlineData(0)]
	[InlineData(1)]
	[InlineData(1000)]
	[InlineData(64 * 1024)]
	[InlineData(5_000_000)]
	public void Compression_RoundTripsAndMatchesFreshContext(int length)
	{
		byte[] data = MakeData(length);

		// Leave something behind in the reused context
		ZstdCompressionUtils.Compress(MakeData(3000));
		byte[] compressed = ZstdCompressionUtils.Compress(data);

		using Compressor fresh = new();
		Assert.Equal(length == 0 ? [] : fresh.Wrap(data).ToArray(), compressed);
		Assert.Equal(data, ZstdCompressionUtils.Decompress(compressed));
	}

	[Fact]
	public void Decompression_WorksAfterCorruptData()
	{
		byte[] data = MakeData(1000);
		byte[] compressed = ZstdCompressionUtils.Compress(data);

		Assert.ThrowsAny<Exception>(() => ZstdCompressionUtils.Decompress([1, 2, 3, 4, 5, 6, 7, 8]));
		Assert.ThrowsAny<Exception>(() => ZstdCompressionUtils.Decompress(compressed[..^10]));
		Assert.Equal(data, ZstdCompressionUtils.Decompress(compressed));
	}

	[Fact]
	public void Compression_WorksOnSeveralThreads()
	{
		Parallel.For(0, 200, i =>
		{
			byte[] data = MakeData(i * 50);
			Assert.Equal(data, ZstdCompressionUtils.Decompress(ZstdCompressionUtils.Compress(data)));
		});
	}

	[Theory]
	[InlineData(false, "i:0123", 0)]
	[InlineData(true, "World.NetworkService.PropSync", 1)]
	[InlineData(false, "Wörld.名前", 1200)]
	[InlineData(true, "", 2_000_000)]
	public void SerializeRpc_MatchesPayload(bool broadcastAll, string target, int length)
	{
		byte[] blob = MakeData(length);
		InternalNetMsg.InternalNetMsgPayload payload = new()
		{
			BroadcastAll = broadcastAll,
			Target = target,
			TargetMethod = 7,
			ByteArrays = [SerializeUtils.Serialize(blob), SerializeUtils.Serialize(blob)],
			StackTrace = "trace"
		};

		Assert.Equal(SerializeUtils.Serialize(payload), InternalNetMsg.SerializeRpc(broadcastAll, target, 7, [blob, blob], "trace"));
	}

	[Fact]
	public void SerializeRpc_MatchesPayloadWithoutArguments()
	{
		InternalNetMsg.InternalNetMsgPayload payload = new() { Target = "i:1", TargetMethod = 3 };

		Assert.Equal(SerializeUtils.Serialize(payload), InternalNetMsg.SerializeRpc(false, "i:1", 3, []));
	}

	private Folder AddFolder(string networkID)
	{
		Folder folder = Globals.LoadInstance<Folder>(World);
		folder.Parent = World.Environment;
		typeof(NetworkedObject).GetProperty(nameof(NetworkedObject.NetworkedObjectID))!.SetValue(folder, networkID);
		return folder;
	}

	[Fact]
	public async Task NetMessage_ResolvesExistingInstancesSynchronously()
	{
		Folder first = AddFolder("1");
		Folder second = AddFolder("2");
		Folder local = AddFolder("");
		byte[] data = new NetMessage().AddInstance("a", second).AddInstance("b", first).AddInstance("local", local).Serialize();

		Task<NetMessage> task = NetMessage.Deserialize(data, World);

		Assert.True(task.IsCompleted);
		NetMessage message = await task;
		Assert.Same(second, message.GetInstance("a"));
		Assert.Same(first, message.GetInstance("b"));
		Assert.Null(message.GetInstance("local"));
	}

	[Fact]
	public async Task NetMessage_WaitsForAllMissingInstancesAtOnce()
	{
		NetMessage message = new NetMessage().AddInstance("present", AddFolder("1"));
		List<Folder> missing = [];
		for (int i = 0; i < 4; i++)
		{
			Folder folder = AddFolder("missing" + i);
			missing.Add(folder);
			message.AddInstance("missing" + i, folder);
			World.NetworkObjects.TryRemove(folder.NetworkedObjectID, out _);
		}

		Task<NetMessage> task = NetMessage.Deserialize(message.Serialize(), World);

		Assert.Equal(4, World.PendingNetObjectsCount);
		missing.ForEach(World.RegisterNetworkedObject);
		NetMessage received = await task;
		Assert.NotNull(received.GetInstance("present"));
		for (int i = 0; i < 4; i++) Assert.Same(missing[i], received.GetInstance("missing" + i));
		Assert.Equal(0, World.PendingNetObjectsCount);
	}

	[Fact]
	public async Task WaitForNetObject_GivesUpAfterTheTimeout()
	{
		Assert.Null(await World.WaitForNetObjectAsync("missing", 10));
		Assert.Equal(0, World.PendingNetObjectsCount);
	}

	private Player AddPlayer(string name)
	{
		Player player = Globals.LoadInstance<Player>(World);
		player.Name = name;
		player.NetworkParent = World.Players;
		player.IsReady = true;
		return player;
	}

	[Fact]
	public void PlayerAdded_FiresWhenPlayerWasLookedUpBefore()
	{
		List<Player> added = [];
		World.Players.PlayerAdded.Connect(added.Add);
		Player player = AddPlayer("Test");

		Assert.Equal(player, World.Players.GetPlayerByID(player.UserID));
		World.Players.Rpc("OnPlayerAdded", player.Name);

		Assert.Equal([player], added);
	}

	[Fact]
	public void GetPlayerByID_ForgetsPlayerThatLeft()
	{
		Player? duringRemoval = null;
		World.Players.PlayerRemoved.Connect((Player plr) => duringRemoval = World.Players.GetPlayerByID(plr.UserID));

		Player first = AddPlayer("Test");
		World.Players.Rpc("OnPlayerAdded", first.Name);
		World.Players.Rpc("OnPlayerRemoved", first.Name);
		typeof(NetworkedObject).GetMethod("ForceDelete", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(first, null);

		Assert.True(first.IsDeleted);
		Assert.Same(first, duringRemoval);
		Assert.Null(World.Players.GetPlayerByID(first.UserID));

		Player second = AddPlayer("Test");
		World.Players.Rpc("OnPlayerAdded", second.Name);
		Assert.Same(second, World.Players.GetPlayerByID(second.UserID));
	}

	[Fact]
	public void Clicked_OnlyFiresForThePlayerOfTheSender()
	{
		List<Player> clicked = [];
		Player target = AddPlayer("Target");
		target.Clicked.Connect(clicked.Add);

		Player player = AddPlayer("Test");
		player.PeerID = 2;
		typeof(NetworkedObject).GetProperty(nameof(NetworkedObject.NetworkedObjectID))!.SetValue(player, "player");
		FieldInfo sender = typeof(NetworkedObject).GetField("RemoteSenderId", BindingFlags.Instance | BindingFlags.NonPublic)!;

		sender.SetValue(target, 3);
		target.Rpc("NetInvokeClicked", player.NetworkedObjectID);
		Assert.Empty(clicked);

		sender.SetValue(target, 2);
		target.Rpc("NetInvokeClicked", player.NetworkedObjectID);
		Assert.Equal([player], clicked);
	}
}
