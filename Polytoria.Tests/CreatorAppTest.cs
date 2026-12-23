// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Creator;
using Polytoria.Creator.LSP;
using Polytoria.Creator.UI;
using Polytoria.Formats;
using Polytoria.Shared;
using Polytoria.Utils;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Polytoria.Tests;

public sealed class CreatorAppTest : IDisposable
{
	private readonly string _folder = Directory.CreateTempSubdirectory("pt_creator_test_").FullName;

	public CreatorAppTest()
	{
		Globals.UseNodes = false;
	}

	public void Dispose()
	{
		Directory.Delete(_folder, true);
	}

	private string AddFile(string path, string content = "")
	{
		string absolutePath = Path.GetFullPath(Path.Join(_folder, path));
		Directory.CreateDirectory(Path.GetDirectoryName(absolutePath)!);
		File.WriteAllText(absolutePath, content);
		return absolutePath;
	}

	private string AddLinkedFile(string path, string id)
	{
		string absolutePath = AddFile(path);
		PackedFormat.WriteMetaId(PackedFormat.GetMetaPath(absolutePath), id);
		return absolutePath;
	}

	private string? ReadId(string path) => PackedFormat.ReadMetaId(PackedFormat.GetMetaPath(Path.Join(_folder, path)));

	[Fact]
	public void MetaSync_WritesOnlyWhatChanged()
	{
		string kept = AddLinkedFile("scripts/kept.luau", "kept");
		AddLinkedFile("changed.luau", "old");
		string added = AddFile("added.luau");
		DateTime oldTime = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		File.SetLastWriteTimeUtc(kept + ".meta", oldTime);

		Dictionary<string, string> index = new() { ["kept"] = "scripts/kept.luau", ["new"] = "changed.luau", ["added"] = "./added.luau" };
		MetaFileSync sync = new(_folder);
		Dictionary<string, string> fileToId = sync.Sync(index);

		Assert.Equal(3, fileToId.Count);
		Assert.Equal("kept", fileToId[kept]);
		Assert.Equal("added", fileToId[added]);
		Assert.Equal("new", ReadId("changed.luau"));
		Assert.Equal("added", ReadId("added.luau"));

		sync.Sync(index);
		Assert.Equal(oldTime, File.GetLastWriteTimeUtc(kept + ".meta"));
	}

	[Fact]
	public void MetaSync_ReadsIdsChangedOnDisk()
	{
		string file = AddLinkedFile("a.luau", "first");
		MetaFileSync sync = new(_folder);
		Assert.Equal("first", sync.Sync([])[file]);

		PackedFormat.WriteMetaId(file + ".meta", "second one");
		Assert.Equal("second one", sync.Sync([])[file]);
	}

	[Fact]
	public void MetaSync_ReadsIdOfFileThatReplacesRemovedOne()
	{
		string removed = AddLinkedFile("a.luau", "id 1");
		string other = AddLinkedFile("b.luau", "id 2");
		DateTime time = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		File.SetLastWriteTimeUtc(removed + ".meta", time);
		File.SetLastWriteTimeUtc(other + ".meta", time);

		MetaFileSync sync = new(_folder);
		Assert.Equal("id 1", sync.Sync([])[removed]);
		File.Delete(removed);
		sync.Sync([]);

		File.Move(other, removed);
		File.Move(other + ".meta", removed + ".meta");
		Assert.Equal("id 2", sync.Sync([])[removed]);
	}

	[Fact]
	public void MetaSync_RemovesEntriesWithoutFile()
	{
		string kept = AddLinkedFile("kept.luau", "kept");
		string orphan = AddLinkedFile("orphan.luau", "orphan");
		File.Delete(orphan);

		Dictionary<string, string> index = new() { ["kept"] = "kept.luau", ["orphan"] = "orphan.luau", ["gone"] = "gone/gone.luau" };
		Dictionary<string, string> fileToId = new MetaFileSync(_folder).Sync(index);

		Assert.Equal([kept], fileToId.Keys);
		Assert.Equal(["kept"], index.Keys);
		Assert.False(File.Exists(orphan + ".meta"));
	}

	[Fact]
	public void MetaSync_IgnoresPolyFolder()
	{
		string orphan = AddLinkedFile(".poly/backup/a.luau", "backup");
		File.Delete(orphan);
		AddLinkedFile(".poly/b.luau", "b");

		Assert.Empty(new MetaFileSync(_folder).Sync([]));
		Assert.True(File.Exists(orphan + ".meta"));
	}

	[Fact]
	public void IsDirectory_IgnoresOtherAttributes()
	{
		string file = AddFile("folder/file.txt");
		string folder = Path.GetDirectoryName(file)!;
		if (OperatingSystem.IsWindows()) File.SetAttributes(folder, File.GetAttributes(folder) | FileAttributes.Archive | FileAttributes.Hidden);

		Assert.True(PathUtils.IsDirectory(folder));
		Assert.False(PathUtils.IsDirectory(file));
		Assert.Throws<FileNotFoundException>(() => PathUtils.IsDirectory(Path.Join(_folder, "missing")));
	}

	[Fact]
	public void ValidateNEZ_RejectsZero()
	{
		Assert.Throws<ArgumentException>(() => AntiCorruption.ValidateNEZ(0));
		AntiCorruption.ValidateNEZ(-1);
		AntiCorruption.ValidateNEZ(0.5f);
	}

	[Theory]
	[InlineData(CompressionLevel.Optimal)]
	[InlineData(CompressionLevel.Fastest)]
	public async Task PackProjectToFile_ContainsLinkedFiles(CompressionLevel compression)
	{
		AddFile("project.ptproj", "{\"ProjectName\":\"Test\"}");
		AddFile("input.json", "{}");
		AddFile("main.poly", "world");
		AddFile("unlinked.txt", "not packed");
		AddFile("scripts/a.luau", new string('a', 5000));
		PackedFormat.WriteMetaId(Path.Join(_folder, "scripts/a.luau.meta"), "a");

		string target = Path.Join(_folder, ".poly.zip");
		await PackedFormat.PackProjectToFile(_folder, target, compression: compression);

		using ZipArchive archive = ZipFile.OpenRead(target);
		Assert.Equal(["index.json", "input.json", "main.poly", "meta.json", "scripts/a.luau"], archive.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
		using StreamReader reader = new(archive.GetEntry("scripts/a.luau")!.Open());
		Assert.Equal(new string('a', 5000), await reader.ReadToEndAsync(TestContext.Current.CancellationToken));
	}

	[Theory]
	[InlineData("local a = b.", 12, LspHelper.Utf8, 12)]
	[InlineData("é = b.", 6, LspHelper.Utf8, 7)]
	[InlineData("é = b.", 6, LspHelper.Utf16, 6)]
	[InlineData("世界.", 3, LspHelper.Utf8, 7)]
	[InlineData("世界.", 3, LspHelper.Utf16, 3)]
	[InlineData("😀x.", 3, LspHelper.Utf8, 6)]
	[InlineData("😀x.", 3, LspHelper.Utf16, 4)]
	[InlineData("😀x.", 3, LspHelper.Utf32, 3)]
	[InlineData("é😀", 0, LspHelper.Utf8, 0)]
	public void LspColumns_CountCodePoints(string line, int column, string encoding, int encodedColumn)
	{
		Assert.Equal(encodedColumn, LspHelper.ToEncodedColumn(line, column, encoding));
		Assert.Equal(column, LspHelper.ToEditorColumn(line, encodedColumn, encoding));
	}

	[Fact(Timeout = 30000)]
	public async Task LspClient_CompletesParallelRequests()
	{
		using FakeLanguageServer server = new();
		Task answering = Task.Run(async () =>
		{
			// Answered in reverse order in blocks, so that many requests are open at the same time
			for (int block = 0; block < 20; block++)
			{
				List<JsonElement> requests = [];
				for (int i = 0; i < 50; i++) requests.Add(await server.ReadAsync());
				requests.Reverse();
				foreach (JsonElement request in requests)
				{
					server.Write($"{{\"jsonrpc\":\"2.0\",\"id\":{request.GetProperty("id")},\"result\":\"{request.GetProperty("method").GetString()}\"}}");
				}
			}
		}, TestContext.Current.CancellationToken);

		string?[] results = await Task.WhenAll(Enumerable.Range(0, 1000).Select(i => Task.Run(() => server.Client.Request("method" + i))));

		Assert.Equal(Enumerable.Range(0, 1000).Select(i => "method" + i), results);
		await answering;
	}

	[Fact(Timeout = 30000)]
	public async Task LspClient_FailsRequestsWhenServerExits()
	{
		using FakeLanguageServer server = new();
		Task<string?> pending = server.Client.Request("completion", TestContext.Current.CancellationToken);
		await server.ReadAsync();
		Assert.False(server.Client.IsClosed);

		server.Exit();

		await Assert.ThrowsAsync<IOException>(() => pending.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
		await Assert.ThrowsAsync<IOException>(() => server.Client.Request("completion", TestContext.Current.CancellationToken));
		Assert.True(server.Client.IsClosed);
	}

	[Fact(Timeout = 30000)]
	public async Task LspClient_StaysUsableAfterCancelledRequest()
	{
		using FakeLanguageServer server = new();
		using CancellationTokenSource cancel = new();
		Task<string?> cancelled = server.Client.Request("cancelled", cancel.Token);
		await server.ReadAsync();
		cancel.Cancel();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);

		Task<string?> next = server.Client.Request("next", TestContext.Current.CancellationToken);
		JsonElement request = await server.ReadAsync();
		Assert.Equal("next", request.GetProperty("method").GetString());
		server.Write($"{{\"jsonrpc\":\"2.0\",\"id\":{request.GetProperty("id")},\"result\":\"ok\"}}");
		Assert.Equal("ok", await next);
	}

	private static readonly Search.SearchResult[] SearchCandidates =
	[
		new Search.InstanceSearchResult() { Primary = "Door", Location = "main/Door", Type = "Part" },
		new Search.InstanceSearchResult() { Primary = "Handle", Location = "main/Door/Handle", Type = "MeshPart" },
		new Search.FileSearchResult() { Primary = "door.luau", Location = "scripts/door.luau", Content = "return 'door'" },
		new Search.FileSearchResult() { Primary = "key.png", Location = "images/key.png" }
	];

	[Theory]
	[InlineData("door", "door.luau", "Door", "Handle")]
	[InlineData("$door", "Door", "door.luau")]
	[InlineData("!DOOR", "Door", "Handle", "door.luau")]
	[InlineData("%door", "door.luau")]
	[InlineData("class:part", "Door")]
	[InlineData("Class:MeshPart door", "Handle")]
	[InlineData("type:instance door", "Door", "Handle")]
	[InlineData("type:instance class:Part", "Door")]
	[InlineData("type:File", "door.luau", "key.png")]
	[InlineData("type:other door")]
	[InlineData("nothing")]
	public void SearchQuery_FiltersAndRanks(string query, params string[] expected)
	{
		Assert.Equal(expected, new SearchQuery(query).Run(SearchCandidates).Select(result => result.Primary));
	}

	[Fact]
	public void SearchFiles_ListsProjectFiles()
	{
		AddFile("main.poly", "world");
		AddFile("scripts/sub/a.luau", "return 1");
		AddFile("scripts/big.txt", new string('x', 1048576));
		AddFile(".git/config.txt", "hidden");
		string locked = AddFile("locked.txt", "locked");

		List<Search.FileSearchResult> files;
		using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
		{
			files = SearchFiles.Collect(_folder, CancellationToken.None);
		}

		Assert.Equal(["locked.txt", "main.poly", "scripts/big.txt", "scripts/sub/a.luau"], files.Select(file => file.Location).Order(StringComparer.Ordinal));
		Assert.Equal("return 1", files.Single(file => file.Primary == "a.luau").Content);
		Assert.All(files.Where(file => file.Primary is "main.poly" or "big.txt"), file => Assert.Null(file.Content));
	}

	private sealed class FakeLanguageServer : IDisposable
	{
		private readonly AnonymousPipeServerStream _toClient = new(PipeDirection.Out);
		private readonly AnonymousPipeServerStream _fromClient = new(PipeDirection.In);
		public readonly TestLspClient Client;

		public FakeLanguageServer()
		{
			Client = new(
				new AnonymousPipeClientStream(PipeDirection.In, _toClient.ClientSafePipeHandle),
				new AnonymousPipeClientStream(PipeDirection.Out, _fromClient.ClientSafePipeHandle));
		}

		// Reads of anonymous pipes block, and a timeout can only end a test that is waiting for a task
		public Task<JsonElement> ReadAsync() => Task.Run(Read);

		private JsonElement Read()
		{
			StringBuilder header = new();
			while (!header.ToString().EndsWith("\r\n\r\n"))
			{
				int value = _fromClient.ReadByte();
				if (value == -1) throw new EndOfStreamException();
				header.Append((char)value);
			}

			byte[] content = new byte[int.Parse(header.ToString()["Content-Length:".Length..])];
			_fromClient.ReadExactly(content);
			return JsonSerializer.Deserialize<JsonElement>(content);
		}

		public void Write(string json)
		{
			_toClient.Write(Encoding.UTF8.GetBytes($"Content-Length: {Encoding.UTF8.GetByteCount(json)}\r\n\r\n{json}"));
		}

		public void Exit() => _toClient.Dispose();

		public void Dispose()
		{
			Exit();
			Client.Dispose();
			_fromClient.Dispose();
		}
	}

	private sealed class TestLspClient(Stream input, Stream output) : LspClientBase(input, output)
	{
		public Task<string?> Request(string method, CancellationToken cancellationToken = default) => SendRequestAsync<string>(method, cancellationToken: cancellationToken);
	}
}
