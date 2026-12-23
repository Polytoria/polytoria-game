// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Client.WebAPI;
using Polytoria.Shared;
using Polytoria.Utils;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Polytoria.Providers.Datastore;

public class PTDatastoreProvider : IDatastoreProvider
{
	private const int MaxReadRequestsPerMinute = 30;
	private const int ReadRequestsPerPlayerModifier = 10;
	private const int MaxWriteRequestsPerMinute = 30;
	private const int WriteRequestsPerPlayerModifier = 10;
	private const double RequestTimeoutSec = 60;

	private static readonly MinuteQuota _readQuota = new();
	private static readonly MinuteQuota _writeQuota = new();

	private string _dsKey = "";
	private readonly PTHttpClient _client = new() { TimeoutSec = RequestTimeoutSec };
	private Task<Dictionary<string, object?>>? _load;
	private Datamodel.Data.Datastore _ds = null!;

	public void Connect(string key, Datamodel.Data.Datastore ds)
	{
		_dsKey = key;
		_ds = ds;
		_client.DefaultRequestHeaders["Authorization"] = PolyServerAPI.AuthToken;
	}

	public bool UseReadRequest()
	{
		return _readQuota.TryUse(MaxReadRequestsPerMinute + (ReadRequestsPerPlayerModifier * _ds.DatastoreService.Root.Players.PlayersCount));
	}

	public bool UseWriteRequest()
	{
		return _writeQuota.TryUse(MaxWriteRequestsPerMinute + (WriteRequestsPerPlayerModifier * _ds.DatastoreService.Root.Players.PlayersCount));
	}

	public async Task<object?> ReadData(string key)
	{
		if (!UseReadRequest()) throw new PTDatastoreQuotaException("Read quota exceeded");

		// Each download holds the whole datastore, so reads share the one that is already running
		if (_load == null || _load.IsCompleted)
		{
			_load = LoadDatastore();
		}

		Dictionary<string, object?> data = await _load;
		return data.GetValueOrDefault(key);
	}

	public async Task WriteData(string key, object? value)
	{
		JsonNode? valueNode = ToJsonNode(value);
		if (!UseWriteRequest()) throw new PTDatastoreQuotaException("Write quota exceeded");

		JsonObject json = [];
		json.Add(key, valueNode);

		List<KeyValuePair<string, string>> formVariables =
		[
			new("key", _dsKey),
			new("data", json.ToJsonString()),
		];

		// Reads that start during or after this write must not share a download that may have missed it
		_load = null;
		try
		{
			using HttpResponseMessage response = await PostDatastore(new FormUrlEncodedContent(formVariables));
			response.EnsureSuccessStatusCode();
		}
		finally
		{
			_load = null;
		}
	}

	private async Task<Dictionary<string, object?>> LoadDatastore()
	{
		using HttpResponseMessage response = await FetchDatastore();

		// The API may answer 404 for a datastore that was never written to
		bool isMissing = response.StatusCode == HttpStatusCode.NotFound;
		if (!isMissing) response.EnsureSuccessStatusCode();

		// Parsed in both cases, so that an error page does not pass for an empty datastore
		Dictionary<string, object?> data = ParseDatastore(PTHttpClient.DecodeText(await response.Content.ReadAsByteArrayAsync()));
		return isMissing ? [] : data;
	}

	protected virtual Task<HttpResponseMessage> FetchDatastore()
	{
		return _client.GetAsync(Globals.ApiEndpoint.PathJoin("/v1/game/server/datastore/get-data?key=" + Uri.EscapeDataString(_dsKey)));
	}

	protected virtual Task<HttpResponseMessage> PostDatastore(HttpContent content)
	{
		return _client.PostAsync(Globals.ApiEndpoint.PathJoin("/v1/game/server/datastore/set-data"), content);
	}

	internal static Dictionary<string, object?> ParseDatastore(string jsonData)
	{
		using JsonDocument document = JsonDocument.Parse(jsonData);
		Dictionary<string, object?> data = [];

		foreach (JsonProperty property in document.RootElement.EnumerateObject())
		{
			JsonElement val = property.Value;

			data[property.Name] = val.ValueKind switch
			{
				JsonValueKind.True or JsonValueKind.False => val.GetBoolean(),
				JsonValueKind.String => val.GetString(),
				JsonValueKind.Number => val.GetDouble(),
				_ => null
			};
		}

		return data;
	}

	internal static JsonNode? ToJsonNode(object? value)
	{
		return value switch
		{
			null => null,
			string stringValue => JsonValue.Create(stringValue),
			bool boolValue => JsonValue.Create(boolValue),
			double doubleValue => JsonValue.Create(doubleValue),
			float floatValue => JsonValue.Create((double)floatValue),
			int intValue => JsonValue.Create(intValue),
			_ => throw new InvalidOperationException("Invalid value type")
		};
	}

	public void Dispose()
	{
		_load = null;
		GC.SuppressFinalize(this);
	}

	public class PTDatastoreQuotaException(string msg) : Exception(msg);
}
