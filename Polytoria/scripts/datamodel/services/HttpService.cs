// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Datamodel.Data;
using Polytoria.Scripting;
using Polytoria.Shared;
using Polytoria.Utils;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;

namespace Polytoria.Datamodel.Services;

[Static("Http"), ExplorerExclude]
[SaveIgnore]
public sealed partial class HttpService : Instance
{
	public record struct HttpServiceLimits(int standard, int trusted) : IScriptObject
	{
		[ScriptMetamethod(ScriptObjectMetamethod.ToString)]
		public static string ToString(HttpServiceLimits? obj)
		{
			if (obj == null || !obj.HasValue) return "<HttpServiceLimits>";
			return $"<HttpServiceLimits: standard={obj.Value.standard}, trusted={obj.Value.trusted}>";
		}
	}
	private record struct TrustedTarget(string origin, string? scopeLimit);

	private const int MaxRequestsPerMinute = 90;
	private int _requestsThisMinute = 0;
	private int _trustedRequestsThisMinute = 0;
	private int _currentMinute;

	private List<TrustedTarget> _trustedTargets = [];
	private PTHttpClient _client = new();

	public override void Init()
	{
		_client = new PTHttpClient();
		base.Init();
	}

	private int GetTrustedRequestAllowance()
	{
		return 300 + (Root.Players.PlayersCount * 150);
	}

	private void CheckRateLimits()
	{
		int minute = (int)DateTimeOffset.Now.ToUnixTimeSeconds() / 60;

		if (minute != _currentMinute)
		{
			_currentMinute = minute;
			_requestsThisMinute = 0;
			_trustedRequestsThisMinute = 0;
		}
	}

	private bool RateLimit(bool isTrusted = false)
	{
		CheckRateLimits();

		if (isTrusted)
		{
			if (_trustedRequestsThisMinute >= GetTrustedRequestAllowance())
			{
				return false;
			}

			_trustedRequestsThisMinute++;
			return true;
		}

		if (_requestsThisMinute >= MaxRequestsPerMinute)
		{
			return false;
		}

		_requestsThisMinute++;
		return true;
	}

	/// <summary>
	/// Gives back a request that was counted in the given minute
	/// </summary>
	private void RefundRequest(int minute, bool isTrusted)
	{
		// The counters have started over since
		if (minute != _currentMinute) return;

		if (isTrusted)
		{
			_trustedRequestsThisMinute--;
		}
		else
		{
			_requestsThisMinute--;
		}
	}

	private bool IsTrusted(Uri uri)
	{
		string origin = $"{uri.Scheme}://{uri.Host}:{uri.Port}";

		foreach (TrustedTarget target in _trustedTargets)
		{
			if (string.Equals(target.origin, origin, StringComparison.OrdinalIgnoreCase))
			{
				if (target.scopeLimit == null || uri.AbsolutePath.StartsWith(target.scopeLimit, StringComparison.OrdinalIgnoreCase))
				{
					return true;
				}
			}
		}

		return false;
	}

	private bool TryAddTrustedTarget(Uri uri, HttpResponseHeaders resHeaders, out TrustedTarget? addedTarget)
	{
		addedTarget = null;

		if (resHeaders.TryGetValues("X-PT-Trusted-World-Id", out IEnumerable<string>? worldIds))
		{
			worldIds = worldIds.Where(id => int.TryParse(id, out int parsedId) && parsedId == Root.WorldID);

			if (worldIds.Any())
			{
				string origin = $"{uri.Scheme}://{uri.Host}:{uri.Port}";

				string? scopeLimit = null;
				if (resHeaders.TryGetValues("X-PT-Limit-Scope", out IEnumerable<string>? scopeLimits))
				{
					scopeLimit = scopeLimits.FirstOrDefault();
				}

				addedTarget = new TrustedTarget(origin, scopeLimit);
				if (!_trustedTargets.Contains((TrustedTarget)addedTarget))
				{
					_trustedTargets.Add((TrustedTarget)addedTarget);
					return true;
				}
				else
				{
					return false;
				}
			}
		}

		return false;
	}

	private bool LegacyRateLimit(PTCallback? callback = null)
	{
		if (!Root.Network.IsServer)
		{
			callback?.Invoke(null, true, "Cannot call Http functions from client");
		}

		bool ratelimit = RateLimit();

		if (!ratelimit)
		{
			callback?.Invoke(null, true, "Http limit exceeded");
			return false;
		}
		return true;
	}

	[ScriptMethod]
	public async Task<HttpResponseData> RequestAsync(HttpRequestData data)
	{
		ServerGuard();

		if (data.URL == "")
		{
			throw new InvalidOperationException("URL is required");
		}

		// Scripts can change the request object while the request is running
		Uri uri = CheckURLFormat(data.URL, Root.IsLocalTest);

		var trusted = IsTrusted(uri);
		if (!RateLimit(trusted))
		{
			throw new Exception("Http limit exceeded");
		}
		int requestMinute = _currentMinute;

		HttpMethod method = data.Method switch
		{
			HttpRequestData.HttpRequestMethodEnum.Get => HttpMethod.Get,
			HttpRequestData.HttpRequestMethodEnum.Post => HttpMethod.Post,
			HttpRequestData.HttpRequestMethodEnum.Put => HttpMethod.Put,
			HttpRequestData.HttpRequestMethodEnum.Patch => HttpMethod.Patch,
			HttpRequestData.HttpRequestMethodEnum.Delete => HttpMethod.Delete,
			_ => throw new InvalidOperationException("Method not supported")
		};

		using HttpRequestMessage msg = CreateRequest(method, uri, data.Body, data.Headers, Root.WorldID);

		if (!Root.IsLocalTest)
		{
			try
			{
				await CheckHostAddressAsync(uri);
			}
			catch
			{
				RefundRequest(requestMinute, trusted);
				throw;
			}
		}

		using HttpResponseMessage res = await _client.SendAsync(msg);
		Dictionary<string, string> headers = [];

		foreach ((string key, IEnumerable<string> val) in res.Headers.Concat(res.Content.Headers))
		{
			if (IsReservedHeader(key)) continue;

			headers[key] = string.Join(",", val);
		}

		if (TryAddTrustedTarget(uri, res.Headers, out TrustedTarget? addedTarget) && addedTarget != null)
		{
			if (!trusted && IsTrusted(uri))
			{
				// readjust ratelimits afterwards
				RefundRequest(requestMinute, false);
				_trustedRequestsThisMinute++;
			}
			PT.Print($"Added trusted target for {addedTarget.Value.origin}" + (addedTarget.Value.scopeLimit != null ? $" with scope {addedTarget.Value.scopeLimit}" : " with no scope limit"));
		}

		HttpResponseData resData = new()
		{
			Success = res.IsSuccessStatusCode,
			StatusCode = (int)res.StatusCode,
			Buffer = await res.Content.ReadAsByteArrayAsync(),
			Headers = headers,
			// check again whether trusted even when a TrustedTarget was added, because the addedTargets scope might not include the request URL
			Trusted = trusted || (addedTarget != null && IsTrusted(uri))
		};

		return resData;
	}

	internal static HttpRequestMessage CreateRequest(HttpMethod method, Uri uri, string? body, Dictionary<string, string>? headers, int worldID)
	{
		HttpRequestMessage msg = new(method, uri);

		if (body != null)
		{
			msg.Content = new StringContent(body);
		}

		if (headers != null)
		{
			foreach ((string key, string val) in headers)
			{
				if (IsReservedHeader(key)) continue;

				if (string.Equals(key, "Content-Type", StringComparison.OrdinalIgnoreCase))
				{
					msg.Content?.Headers.ContentType = MediaTypeHeaderValue.Parse(val);
				}
				else
				{
					msg.Headers.Add(key, val);
				}
			}
		}
		msg.Headers.Add("PT-Game-ID", worldID.ToString());

		return msg;
	}

	/// <summary>
	/// Whether a header is set by the engine and hidden from scripts
	/// </summary>
	private static bool IsReservedHeader(string key)
	{
		string normalized = key.ToLowerInvariant().Replace("-", "").Replace("_", "").Replace(" ", "");
		return normalized.Contains("ptgameid");
	}

	public static async Task CheckURLPassAsync(string url, bool isLocalTest)
	{
		Uri uri = CheckURLFormat(url, isLocalTest);

		if (!isLocalTest)
		{
			await CheckHostAddressAsync(uri);
		}
	}

	private static Uri CheckURLFormat(string url, bool isLocalTest)
	{
		// Check valid URL
		if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? parsedUri))
		{
			throw new InvalidOperationException("Invalid URL");
		}

		// Block non-HTTP(S) schemes
		if (parsedUri.Scheme != Uri.UriSchemeHttps && parsedUri.Scheme != Uri.UriSchemeHttp)
		{
			throw new InvalidOperationException("Invalid URL scheme");
		}

		if (!isLocalTest)
		{
			if (parsedUri.Scheme != Uri.UriSchemeHttps)
			{
				throw new InvalidOperationException("Only HTTPs is allowed in production");
			}

			// Block localhost/loopback
			string host = parsedUri.Host.ToLowerInvariant();

			if (host == "localhost" || host == "loopback")
			{
				throw new InvalidOperationException("Access to localhost is not allowed in production");
			}

			// Block raw IP addresses
			if (IPAddress.TryParse(host, out _))
			{
				throw new InvalidOperationException("Access to raw IP addresses is not allowed in production");
			}
		}

		return parsedUri;
	}

	private static async Task CheckHostAddressAsync(Uri uri)
	{
		var addresses = await Dns.GetHostAddressesAsync(uri.Host);
		if (addresses.Any(ip => ip.IsPrivate()))
		{
			throw new InvalidOperationException("Access to private IP addresses is not allowed in production");
		}
	}

	[ScriptMethod]
	public async Task<string> GetAsync(string url, Dictionary<string, string>? headers = null)
	{
		HttpResponseData response = await RequestAsync(new() { URL = url, Method = HttpRequestData.HttpRequestMethodEnum.Get, Headers = headers });
		return response.Body;
	}

	[ScriptMethod]
	public async Task<string> PostAsync(string url, string body, Dictionary<string, string>? headers = null)
	{
		HttpResponseData response = await RequestAsync(new() { URL = url, Body = body, Method = HttpRequestData.HttpRequestMethodEnum.Post, Headers = headers });
		return response.Body;
	}

	[ScriptMethod]
	public async Task<string> PutAsync(string url, string body, Dictionary<string, string>? headers = null)
	{
		HttpResponseData response = await RequestAsync(new() { URL = url, Body = body, Method = HttpRequestData.HttpRequestMethodEnum.Put, Headers = headers });
		return response.Body;
	}

	[ScriptMethod]
	public async Task<string> DeleteAsync(string url, string body, Dictionary<string, string>? headers = null)
	{
		HttpResponseData response = await RequestAsync(new() { URL = url, Body = body, Method = HttpRequestData.HttpRequestMethodEnum.Delete, Headers = headers });
		return response.Body;
	}

	[ScriptMethod]
	public async Task<string> PatchAsync(string url, string body, Dictionary<string, string>? headers = null)
	{
		HttpResponseData response = await RequestAsync(new() { URL = url, Body = body, Method = HttpRequestData.HttpRequestMethodEnum.Patch, Headers = headers });
		return response.Body;
	}

	[ScriptMethod]
	public async Task<byte[]> GetBufferAsync(string url, Dictionary<string, string>? headers = null)
	{
		HttpResponseData response = await RequestAsync(new() { URL = url, Method = HttpRequestData.HttpRequestMethodEnum.Get, Headers = headers });
		return response.Buffer;
	}

	[ScriptMethod]
	public async Task<byte[]> PostBufferAsync(string url, string body, Dictionary<string, string>? headers = null)
	{
		HttpResponseData response = await RequestAsync(new() { URL = url, Body = body, Method = HttpRequestData.HttpRequestMethodEnum.Post, Headers = headers });
		return response.Buffer;
	}

	[ScriptMethod]
	public async Task<byte[]> PutBufferAsync(string url, string body, Dictionary<string, string>? headers = null)
	{
		HttpResponseData response = await RequestAsync(new() { URL = url, Body = body, Method = HttpRequestData.HttpRequestMethodEnum.Put, Headers = headers });
		return response.Buffer;
	}

	[ScriptMethod]
	public async Task<byte[]> DeleteBufferAsync(string url, string body, Dictionary<string, string>? headers = null)
	{
		HttpResponseData response = await RequestAsync(new() { URL = url, Body = body, Method = HttpRequestData.HttpRequestMethodEnum.Delete, Headers = headers });
		return response.Buffer;
	}

	[ScriptMethod]
	public async Task<byte[]> PatchBufferAsync(string url, string body, Dictionary<string, string>? headers = null)
	{
		HttpResponseData response = await RequestAsync(new() { URL = url, Body = body, Method = HttpRequestData.HttpRequestMethodEnum.Patch, Headers = headers });
		return response.Buffer;
	}

	[ScriptMethod]
	public HttpServiceLimits GetLimits()
	{
		CheckRateLimits();

		return new HttpServiceLimits(
			standard: MaxRequestsPerMinute - _requestsThisMinute,
			trusted: GetTrustedRequestAllowance() - _trustedRequestsThisMinute
		);
	}

	[ScriptMethod, Attributes.Obsolete("Use GetAsync instead")]
	public void Get(string url, PTCallback? callback = null, Dictionary<string, string>? headers = null)
	{
		ServerGuard();
		if (LegacyRateLimit(callback))
		{
			DoLegacyRequest(HttpMethod.Get, url, null, callback, headers);
		}
	}

	[ScriptMethod, Attributes.Obsolete("Use PostAsync instead")]
	public void Post(string url, string body, PTCallback? callback = null, Dictionary<string, string>? headers = null)
	{
		ServerGuard();
		if (LegacyRateLimit(callback))
		{
			DoLegacyRequest(HttpMethod.Post, url, body, callback, headers);
		}
	}

	[ScriptMethod, Attributes.Obsolete("Use PutAsync instead")]
	public void Put(string url, string body, PTCallback? callback = null, Dictionary<string, string>? headers = null)
	{
		ServerGuard();
		if (LegacyRateLimit(callback))
		{
			DoLegacyRequest(HttpMethod.Put, url, body, callback, headers);
		}
	}

	[ScriptMethod, Attributes.Obsolete("Use DeleteAsync instead")]
	public void Delete(string url, string body, PTCallback? callback = null, Dictionary<string, string>? headers = null)
	{
		ServerGuard();
		if (LegacyRateLimit(callback))
		{
			DoLegacyRequest(HttpMethod.Delete, url, body, callback, headers);
		}
	}

	[ScriptMethod, Attributes.Obsolete("Use PatchAsync instead")]
	public void Patch(string url, string body, PTCallback? callback = null, Dictionary<string, string>? headers = null)
	{
		ServerGuard();
		if (LegacyRateLimit(callback))
		{
			DoLegacyRequest(HttpMethod.Patch, url, body, callback, headers);
		}
	}

	private async void DoLegacyRequest(HttpMethod method, string url, string? body, PTCallback? callback, Dictionary<string, string>? headers)
	{
		try
		{
			await CheckURLPassAsync(url, Root.IsLocalTest);
		}
		catch (Exception ex)
		{
			callback?.Invoke(null, false, ex.Message);
			return;
		}

		try
		{
			using HttpRequestMessage msg = CreateRequest(method, new(url), body, headers, Root.WorldID);
			using HttpResponseMessage res = await _client.SendAsync(msg);

			res.EnsureSuccessStatusCode();

			string resContent = PTHttpClient.DecodeText(await res.Content.ReadAsByteArrayAsync());
			callback?.Invoke(resContent, false, "");
		}
		catch (Exception ex)
		{
			callback?.Invoke(null, true, ex.Message);
		}
	}

	private void ServerGuard()
	{
		if (!Root.Network.IsServer) throw new InvalidOperationException("Http can only be accessed by server");
	}
}
