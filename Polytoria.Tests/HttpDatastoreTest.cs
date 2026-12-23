// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Datamodel;
using Polytoria.Datamodel.Services;
using Polytoria.Providers.Datastore;
using Polytoria.Schemas.API;
using Polytoria.Scripting;
using Polytoria.Scripting.Luau;
using Polytoria.Shared;
using Polytoria.Utils;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Datastore = Polytoria.Datamodel.Data.Datastore;

namespace Polytoria.Tests;

public class HttpDatastoreTest
{
	[Fact]
	public void MinuteQuota_LimitsUsesPerMinute()
	{
		MinuteQuota quota = new();

		Assert.True(quota.TryUse(2, 1));
		Assert.True(quota.TryUse(2, 1));
		Assert.False(quota.TryUse(2, 1));
		Assert.True(quota.TryUse(3, 1));
		Assert.False(quota.TryUse(3, 1));
	}

	[Fact]
	public void MinuteQuota_StartsOverEveryMinute()
	{
		MinuteQuota quota = new();

		// 61 is the same minute of the hour as 1
		foreach (long minute in new long[] { 1, 2, 3, 61 })
		{
			Assert.True(quota.TryUse(1, minute));
			Assert.False(quota.TryUse(1, minute));
		}
	}

	[Theory]
	[InlineData("https://example.com/a?b=c", "https://example.com/a?b=c")]
	[InlineData("https://example.com/s?q=hello%20world&tag=a%26b%2Bc%2Fd%3D", "https://example.com/s?q=hello%20world&tag=a%26b%2Bc%2Fd%3D")]
	[InlineData("https://example.com/s?q=hello world", "https://example.com/s?q=hello%20world")]
	[InlineData("https://example.com/%C3%A9", "https://example.com/%C3%A9")]
	[InlineData("https://example.com/\u00e9", "https://example.com/%C3%A9")]
	public void GetRequestURL_KeepsEscapes(string url, string expected)
	{
		Assert.Equal(expected, PTHttpClient.GetRequestURL(new Uri(url)));
	}

	[Fact]
	public void GetRequestURL_RejectsMissingAndRelativeURLs()
	{
		Assert.Throws<InvalidOperationException>(() => PTHttpClient.GetRequestURL(null));
		Assert.Throws<InvalidOperationException>(() => PTHttpClient.GetRequestURL(new Uri("/relative", UriKind.Relative)));
	}

	[Fact]
	public async Task CreateResponse_KeepsContentHeadersButNotTheDeclaredLength()
	{
		using HttpResponseMessage response = PTHttpClient.CreateResponse(200, ["X-Test: a:b", "Content-Type: text/plain; charset=bogus", "content-length: 999", "broken"], [1, 2, 3]);

		Assert.Equal(["a:b"], response.Headers.GetValues("X-Test"));
		Assert.Equal(["text/plain; charset=bogus"], response.Content.Headers.GetValues("Content-Type"));
		Assert.Equal(3, response.Content.Headers.ContentLength);
		Assert.Equal([1, 2, 3], await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
	}

	[Theory]
	[InlineData(null)]
	[InlineData("application/json")]
	[InlineData("application/json; charset=utf-8")]
	[InlineData("application/json; charset=utf8")]
	[InlineData("application/json; charset=bogus")]
	[InlineData("application/json; charset=iso-8859-1")]
	public async Task ReadJsonAsync_IgnoresTheDeclaredCharset(string? contentType)
	{
		string[] headers = contentType == null ? [] : ["Content-Type: " + contentType];
		using HttpResponseMessage response = PTHttpClient.CreateResponse(200, headers, Encoding.UTF8.GetBytes("{\"username\":\"h\u00e9llo\"}"));

		APIMeResponse me = await PTHttpClient.ReadJsonAsync(response.Content, APIGenerationContext.Default.APIMeResponse);
		Assert.Equal("h\u00e9llo", me.Username);
	}

	[Fact]
	public void DecodeText_FollowsByteOrderMark()
	{
		const string text = "h\u00e9llo";

		Assert.Equal(text, PTHttpClient.DecodeText(Encoding.UTF8.GetBytes(text)));
		Assert.Equal(text, PTHttpClient.DecodeText([.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(text)]));
		Assert.Equal(text, PTHttpClient.DecodeText([.. Encoding.Unicode.Preamble, .. Encoding.Unicode.GetBytes(text)]));
		Assert.Equal("", PTHttpClient.DecodeText([]));
	}

	[Theory]
	[InlineData("PT-Game-ID")]
	[InlineData("pt_game_id")]
	[InlineData("X-PtGameId")]
	public void CreateRequest_IgnoresForgedGameID(string header)
	{
		using HttpRequestMessage msg = CreateRequest(new() { [header] = "123", ["X-Other"] = "1" });

		Assert.Equal(["7"], msg.Headers.GetValues("PT-Game-ID"));
		Assert.Equal(["1"], msg.Headers.GetValues("X-Other"));
		Assert.Equal(2, msg.Headers.Count());
	}

	[Theory]
	[InlineData("application/json")]
	[InlineData("application/json; charset=utf-8")]
	public void CreateRequest_AcceptsContentType(string contentType)
	{
		using HttpRequestMessage msg = CreateRequest(new() { ["content-type"] = contentType });

		Assert.Equal(contentType, msg.Content!.Headers.ContentType!.ToString());
	}

	[Theory]
	[InlineData("Content-Type", "not a type")]
	[InlineData("Content-Type", "text/plain\r\nX-Injected: 1")]
	[InlineData("X-Other", "1\r\nX-Injected: 1")]
	public void CreateRequest_RejectsInvalidValues(string header, string value)
	{
		Assert.Throws<FormatException>(() => CreateRequest(new() { [header] = value }));
	}

	[Fact]
	public void CreateRequest_RejectsContentHeaders()
	{
		Assert.Throws<InvalidOperationException>(() => CreateRequest(new() { ["Content-Length"] = "1" }));
	}

	private static HttpRequestMessage CreateRequest(Dictionary<string, string> headers)
	{
		return HttpService.CreateRequest(HttpMethod.Post, new Uri("https://example.com"), "body", headers, 7);
	}

	[Fact]
	public void PushValueToLua_PushesStringDictionaryAsTable()
	{
		using LuauProvider provider = new();
		using LuaState state = new();

		provider.PushValueToLua(state, new Dictionary<string, string> { ["Content-Type"] = "text/plain" });
		state.GetField(-1, "Content-Type");

		Assert.Equal("text/plain", state.ToString(-1));
	}

	[Fact]
	public void ParseDatastore_ReadsSupportedValues()
	{
		Dictionary<string, object?> data = PTDatastoreProvider.ParseDatastore("""{"n":1.5,"i":2,"s":"x","t":true,"f":false,"z":null,"a":[1]}""");

		Assert.Equal(1.5, data["n"]);
		Assert.Equal(2.0, data["i"]);
		Assert.Equal("x", data["s"]);
		Assert.Equal(true, data["t"]);
		Assert.Equal(false, data["f"]);
		Assert.Null(data["z"]);
		Assert.Null(data["a"]);
	}

	[Fact]
	public void ToJsonNode_KeepsEverySupportedType()
	{
		Assert.Null(PTDatastoreProvider.ToJsonNode(null));
		Assert.Equal("5", PTDatastoreProvider.ToJsonNode(5)!.ToJsonString());
		Assert.Equal("5", PTDatastoreProvider.ToJsonNode(5.0)!.ToJsonString());
		Assert.Equal("0.5", PTDatastoreProvider.ToJsonNode(0.5f)!.ToJsonString());
		Assert.Equal("true", PTDatastoreProvider.ToJsonNode(true)!.ToJsonString());
		Assert.Equal("\"x\"", PTDatastoreProvider.ToJsonNode("x")!.ToJsonString());
		Assert.Throws<InvalidOperationException>(() => PTDatastoreProvider.ToJsonNode(new object()));
	}

	[Fact]
	public async Task Datastore_OverlappingReadsShareOneDownload()
	{
		StubDatastoreProvider provider = new();

		Task<object?> first = provider.ReadData("a");
		Task<object?> second = provider.ReadData("b");
		Task<object?> missing = provider.ReadData("c");
		Assert.Single(provider.Fetches);

		provider.Fetches[0].SetResult(Response(HttpStatusCode.OK, """{"a":1,"b":"x"}"""));
		Assert.Equal(1.0, await first);
		Assert.Equal("x", await second);
		Assert.Null(await missing);

		// A key that is gone from a later download has no value any more
		Task<object?> later = provider.ReadData("a");
		Assert.Equal(2, provider.Fetches.Count);
		provider.Fetches[1].SetResult(Response(HttpStatusCode.OK, "{}"));
		Assert.Null(await later);
	}

	[Fact]
	public async Task Datastore_ReadsDoNotShareDownloadsAcrossAWrite()
	{
		StubDatastoreProvider provider = new();

		Task<object?> before = provider.ReadData("a");
		Task write = provider.WriteData("a", 2.0);
		Task<object?> during = provider.ReadData("a");
		Assert.Equal(2, provider.Fetches.Count);

		provider.Posts[0].SetResult(Response(HttpStatusCode.OK, ""));
		await write;
		Task<object?> after = provider.ReadData("a");
		Assert.Equal(3, provider.Fetches.Count);

		provider.Fetches[0].SetResult(Response(HttpStatusCode.OK, """{"a":1}"""));
		provider.Fetches[1].SetResult(Response(HttpStatusCode.OK, """{"a":1}"""));
		provider.Fetches[2].SetResult(Response(HttpStatusCode.OK, """{"a":2}"""));
		Assert.Equal(1.0, await before);
		Assert.Equal(1.0, await during);
		Assert.Equal(2.0, await after);
	}

	[Fact]
	public async Task Datastore_FailedDownloadFailsItsReadsOnly()
	{
		StubDatastoreProvider provider = new();

		Task<object?> first = provider.ReadData("a");
		Task<object?> second = provider.ReadData("a");
		provider.Fetches[0].SetResult(Response(HttpStatusCode.InternalServerError, """{"message":"x"}"""));
		await Assert.ThrowsAsync<HttpRequestException>(() => first);
		await Assert.ThrowsAsync<HttpRequestException>(() => second);

		Task<object?> retry = provider.ReadData("a");
		provider.Fetches[1].SetResult(Response(HttpStatusCode.OK, """{"a":1}"""));
		Assert.Equal(1.0, await retry);
	}

	[Fact]
	public async Task Datastore_NotFoundIsEmptyUnlessItIsAnErrorPage()
	{
		StubDatastoreProvider provider = new();

		Task<object?> missing = provider.ReadData("message");
		provider.Fetches[0].SetResult(Response(HttpStatusCode.NotFound, """{"message":"x"}"""));
		Assert.Null(await missing);

		Task<object?> errorPage = provider.ReadData("message");
		provider.Fetches[1].SetResult(Response(HttpStatusCode.NotFound, "<html>"));
		await Assert.ThrowsAnyAsync<JsonException>(() => errorPage);
	}

	[Theory]
	[InlineData(0)]
	[InlineData(429)]
	[InlineData(500)]
	public async Task Datastore_FailedWriteThrows(int statusCode)
	{
		StubDatastoreProvider provider = new();

		Task write = provider.WriteData("a", "x");
		provider.Posts[0].SetResult(Response((HttpStatusCode)statusCode, ""));
		await Assert.ThrowsAsync<HttpRequestException>(() => write);
	}

	[Fact]
	public async Task Datastore_RejectedSaveDoesNotStopTheScript()
	{
		StubDatastoreProvider provider = new();
		Datastore datastore = new() { Provider = provider };

		Task save = datastore.SetAsync(new ServerScript(), "a", "x");
		provider.Posts[0].SetResult(Response(HttpStatusCode.InternalServerError, ""));
		await save;

		TaskCompletionSource<object?[]> result = new();
		datastore.Set("a", "x", new PTCallback(args => result.SetResult(args ?? [])));
		provider.Posts[1].SetResult(Response(HttpStatusCode.InternalServerError, ""));
		Assert.Equal(false, (await result.Task)[0]);
	}

	private static HttpResponseMessage Response(HttpStatusCode statusCode, string body)
	{
		return PTHttpClient.CreateResponse((long)statusCode, [], Encoding.UTF8.GetBytes(body));
	}

	private sealed class StubDatastoreProvider : PTDatastoreProvider
	{
		public readonly List<TaskCompletionSource<HttpResponseMessage>> Fetches = [];
		public readonly List<TaskCompletionSource<HttpResponseMessage>> Posts = [];

		public StubDatastoreProvider()
		{
			Globals.UseNodes = false;
			World world = new();
			world.Root = world;
			world.InitEntry();
			world.Setup();

			Connect("test", new Datastore { DatastoreService = world.Datastore });
		}

		protected override Task<HttpResponseMessage> FetchDatastore()
		{
			Fetches.Add(new());
			return Fetches[^1].Task;
		}

		protected override Task<HttpResponseMessage> PostDatastore(HttpContent content)
		{
			Posts.Add(new());
			return Posts[^1].Task;
		}
	}
}
