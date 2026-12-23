// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading.Tasks;
#if !USE_NATIVE_HTTP
using System;
using System.Net;
#endif

namespace Polytoria.Shared;

public partial class PTHttpClient
{
	// Godot reads at most this many bytes of a response per frame
	private const int DefaultDownloadChunkSize = 1024 * 1024;
#if USE_NATIVE_HTTP
	private static readonly HttpClient _httpClient = new(
		new HttpClientHandler
		{
			AllowAutoRedirect = false
		}
	);
#endif
	public Dictionary<string, string> DefaultRequestHeaders { get; set; } = [];

	/// <summary>
	/// Longest time a request may take from start to finish, 0 for no limit.
	/// A request that takes longer completes with status code 0, like any other connection failure.
	/// </summary>
	public double TimeoutSec { get; init; }

	public PTHttpClient()
	{
		DefaultRequestHeaders["User-Agent"] = $"Polytoria Client {Globals.AppVersion}";
	}

#if !USE_NATIVE_HTTP
	public Task<HttpResponseMessage> SendAsync(HttpRequestMessage msg)
	{
		// Check nohttp feature flag
		if (Globals.UseNoHttp) throw new HttpRequestException("Http is disabled via feature flag");

		List<string> headers = [];

		foreach ((string k, string v) in DefaultRequestHeaders)
		{
			headers.Add(k + ": " + v);
		}

		foreach (var item in msg.Headers)
		{
			headers.Add(item.Key + ": " + string.Join(", ", item.Value));
		}

		// Add content headers if present
		if (msg.Content != null)
		{
			foreach (var item in msg.Content.Headers)
			{
				headers.Add(item.Key + ": " + string.Join(", ", item.Value));
			}
		}

		TaskCompletionSource<HttpResponseMessage> tcs = new();

		// needs to be callable due to add_child
		Callable.From(() =>
		{
			// Workaround since callable dont support async
			async void a()
			{
				HttpRequest? req = null;

				try
				{
					byte[] body = msg.Content != null ? await msg.Content.ReadAsByteArrayAsync() : [];

					req = new()
					{
						DownloadChunkSize = DefaultDownloadChunkSize,
						MaxRedirects = 0,
						Timeout = TimeoutSec
					};

					Globals.Singleton.AddChild(req);

					req.RequestCompleted += (result, responseCode, responseHeaders, responseBody) =>
					{
						req.QueueFree();

						try
						{
							tcs.TrySetResult(CreateResponse(responseCode, responseHeaders, responseBody));
						}
						catch (Exception ex)
						{
							tcs.TrySetException(ex);
						}
					};

					Error error = req.RequestRaw(
						GetRequestURL(msg.RequestUri),
						[.. headers],
						Enum.Parse<Godot.HttpClient.Method>(msg.Method.Method.ToLower().Capitalize()),
						new ReadOnlySpan<byte>(body)
					);

					// Godot also raises RequestCompleted after CantConnect
					if (error != Error.Ok && error != Error.CantConnect)
					{
						throw new HttpRequestException($"HttpRequest failed with error: {error}");
					}
				}
				catch (Exception ex)
				{
					req?.QueueFree();
					tcs.TrySetException(ex);
				}
			}

			a();
		}).CallDeferred();

		return tcs.Task;
	}

	internal static string GetRequestURL(Uri? uri)
	{
		if (uri == null) throw new InvalidOperationException("URL is null");

		// Uri.ToString() would undo escapes such as %20
		return uri.AbsoluteUri;
	}

	internal static HttpResponseMessage CreateResponse(long statusCode, string[] headers, byte[] body)
	{
		HttpResponseMessage response = new((HttpStatusCode)statusCode)
		{
			Content = new ByteArrayContent(body)
		};

		foreach (string header in headers)
		{
			string[] parts = header.Split(':', 2);
			if (parts.Length != 2) continue;

			string name = parts[0].Trim();
			string value = parts[1].Trim();

			if (response.Headers.TryAddWithoutValidation(name, value)) continue;

			// The declared length does not match the body when Godot has decompressed it
			if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) continue;

			response.Content.Headers.TryAddWithoutValidation(name, value);
		}

		return response;
	}
#else
	public Task<HttpResponseMessage> SendAsync(HttpRequestMessage msg)
	{
		foreach ((string key, string val) in DefaultRequestHeaders)
		{
			msg.Headers.TryAddWithoutValidation(key, val);
		}
		return _httpClient.SendAsync(msg);
	}
#endif

	public async Task<HttpResponseMessage> GetAsync(string url)
	{
		using HttpRequestMessage msg = new(HttpMethod.Get, url);
		return await SendAsync(msg);
	}

	public async Task<T?> GetFromJsonAsync<T>(string url, JsonTypeInfo<T> jsonTypeInfo)
	{
		using HttpRequestMessage msg = new(HttpMethod.Get, url);
		msg.Headers.TryAddWithoutValidation("Accept", "application/json");

		using HttpResponseMessage response = await SendAsync(msg);
		response.EnsureSuccessStatusCode();

		return await ReadJsonAsync(response.Content, jsonTypeInfo);
	}

	public async Task<byte[]> GetByteArrayAsync(string url)
	{
		using HttpResponseMessage response = await GetAsync(url);
		response.EnsureSuccessStatusCode();

		return await response.Content.ReadAsByteArrayAsync();
	}

	public async Task<HttpResponseMessage> PostAsync(string url, HttpContent content)
	{
		using HttpRequestMessage msg = new(HttpMethod.Post, url)
		{
			Content = content
		};

		return await SendAsync(msg);
	}

	public async Task<HttpResponseMessage> PostAsJsonAsync<T>(string url, T value, JsonTypeInfo<T> jsonTypeInfo)
	{
		string json = JsonSerializer.Serialize(value, jsonTypeInfo);

		using HttpRequestMessage msg = new(HttpMethod.Post, url)
		{
			Content = new StringContent(json, Encoding.UTF8, "application/json")
		};

		return await SendAsync(msg);
	}

	public async Task<string> GetStringAsync(string url)
	{
		using HttpResponseMessage response = await GetAsync(url);
		response.EnsureSuccessStatusCode();

		return DecodeText(await response.Content.ReadAsByteArrayAsync());
	}

	/// <summary>
	/// Reads a JSON response body. Unlike ReadFromJsonAsync, this ignores the charset the server declares.
	/// </summary>
	internal static async Task<T?> ReadJsonAsync<T>(HttpContent content, JsonTypeInfo<T> jsonTypeInfo)
	{
		return JsonSerializer.Deserialize(DecodeText(await content.ReadAsByteArrayAsync()), jsonTypeInfo);
	}

	/// <summary>
	/// Decodes a response body as its byte order mark says, or else as UTF-8.
	/// The charset the server declares is ignored, because it can be wrong or unknown.
	/// </summary>
	internal static string DecodeText(byte[] body)
	{
		using StreamReader reader = new(new MemoryStream(body));
		return reader.ReadToEnd();
	}
}
