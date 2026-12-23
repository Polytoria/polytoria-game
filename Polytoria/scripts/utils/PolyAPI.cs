// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Datamodel;
using Polytoria.Schemas.API;
using Polytoria.Shared;
using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace Polytoria.Utils;

public static class PolyAPI
{
	private static readonly PTHttpClient _client = new();
	private static readonly float[] _retryDelays = [2, 5, 15];

	public static void SetAuthToken(string userToken)
	{
		// Remove Authorization if exists
		_client.DefaultRequestHeaders.Remove("Authorization");
		_client.DefaultRequestHeaders.Add("Authorization", "Bearer " + userToken);
	}

	public static void ClearAuthToken()
	{
		_client.DefaultRequestHeaders.Remove("Authorization");
	}

	/// <summary>
	/// Repeats a request that failed because of the connection or the server, until it succeeds, the owner is deleted or the attempts run out
	/// </summary>
	internal static async Task<T> WithRetry<T>(NetworkedObject owner, Func<Task<T>> request)
	{
		for (int attempt = 0; ; attempt++)
		{
			try
			{
				return await request();
			}
			catch (Exception ex) when (attempt < _retryDelays.Length && IsTemporary(ex))
			{
				await Globals.Singleton.WaitAsync(_retryDelays[attempt]);
				if (owner.IsDeleted) throw;
			}
		}
	}

	private static bool IsTemporary(Exception ex)
	{
		// Without a response there is no status, or 0 from Godot's client
		return ex is TaskCanceledException
			or HttpRequestException { StatusCode: null or 0 or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError };
	}

	public static Task<APIUserInfo> GetUserFromID(int userID)
	{
		return _client.GetFromJsonAsync(
			Globals.ApiEndpoint.PathJoin("/v1/users/" + userID.ToString()),
			APIGenerationContext.Default.APIUserInfo
		);
	}

	public static Task<APIMeResponse> GetCurrentUser()
	{
		return _client.GetFromJsonAsync(
			Globals.MainEndpoint.PathJoin("/api/users/me"),
			APIGenerationContext.Default.APIMeResponse
		);
	}

	public static async Task<APIJoinPlaceResponse> RequestJoinGame(APIJoinPlaceRequest req)
	{
		HttpResponseMessage response = await _client.PostAsJsonAsync(
			Globals.MainEndpoint.PathJoin("/api/places/join"),
			req,
			APIGenerationContext.Default.APIJoinPlaceRequest
		);

		response.EnsureSuccessStatusCode();

		APIJoinPlaceResponse result = await PTHttpClient.ReadJsonAsync(
			response.Content,
			APIGenerationContext.Default.APIJoinPlaceResponse
		);

		return result;
	}

	public static Task<APIAvatarResponse> GetUserAvatarFromID(int userID)
	{
		return _client.GetFromJsonAsync(
			Globals.ApiEndpoint.PathJoin("/v1/users/" + userID.ToString() + "/avatar"),
			APIGenerationContext.Default.APIAvatarResponse
		);
	}

	public static Task<APIPlaceInfo> GetWorldFromID(int placeID)
	{
		return _client.GetFromJsonAsync(
			Globals.ApiEndpoint.PathJoin("/v1/places/" + placeID.ToString()),
			APIGenerationContext.Default.APIPlaceInfo
		);
	}
	public static Task<APIGuildInfo> GetGuildFromID(int guildID)
	{
		return _client.GetFromJsonAsync(
			Globals.ApiEndpoint.PathJoin("/v1/guilds/" + guildID.ToString()),
			APIGenerationContext.Default.APIGuildInfo
		);
	}

	public static Task<APIPlaceMedia[]?> GetWorldMedia(int placeID)
	{
		return _client.GetFromJsonAsync(
			Globals.ApiEndpoint.PathJoin("/v1/places/" + placeID.ToString() + "/media"),
			APIGenerationContext.Default.APIPlaceMediaArray
		);
	}

	public static Task<APIWorldOfTheWeekResponse> GetWorldOfTheWeek()
	{
		return _client.GetFromJsonAsync(
			Globals.ApiEndpoint.PathJoin("/v1/places/world-of-the-week"),
			APIGenerationContext.Default.APIWorldOfTheWeekResponse
		);
	}

	public static Task<APIFeedPostRoot> GetFeedPosts(int page = 1)
	{
		return _client.GetFromJsonAsync(
			Globals.MainEndpoint.PathJoin("/api/feed?page=" + page.ToString()),
			APIGenerationContext.Default.APIFeedPostRoot
		);
	}

	public static Task<APIWorldsRoot> GetWorlds(int page = 1)
	{
		return _client.GetFromJsonAsync(
			Globals.MainEndpoint.PathJoin("/api/places?page=" + page.ToString()),
			APIGenerationContext.Default.APIWorldsRoot
		);
	}

	public static Task<APIStoreItem> GetStoreItem(int id)
	{
		return _client.GetFromJsonAsync(
			Globals.ApiEndpoint.PathJoin("/v1/store/" + id),
			APIGenerationContext.Default.APIStoreItem
		);
	}

#if CREATOR
	public static Task<APILibraryResponse> GetLibrary(LibraryQueryTypeEnum type, int page = 1, string searchQuery = "")
	{
		string queryType = type switch
		{
			LibraryQueryTypeEnum.Model => "model",
			LibraryQueryTypeEnum.Image => "decal",
			LibraryQueryTypeEnum.Audio => "audio",
			LibraryQueryTypeEnum.Mesh => "mesh",
			LibraryQueryTypeEnum.Addon => "addon",
			_ => ""
		};
		return _client.GetFromJsonAsync(
			Globals.MainEndpoint.PathJoin($"/api/library?page={page}&search={searchQuery.URIEncode()}&type={queryType}"),
			APIGenerationContext.Default.APILibraryResponse
		);
	}
#endif

	public static Task<string> GetProfanityList()
	{
		return _client.GetStringAsync(Globals.ApiEndpoint.PathJoin("/v1/game/server/profanity"));
	}
}
