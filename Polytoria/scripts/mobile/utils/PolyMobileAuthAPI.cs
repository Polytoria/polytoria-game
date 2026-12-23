// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Schemas.API;
using Polytoria.Shared;
using Polytoria.Utils;
using System;
using System.Net.Http;
using System.Security.Authentication;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace Polytoria.Mobile.Utils;

public static class PolyMobileAuthAPI
{
	private static readonly PTHttpClient _client = new();
	private static string _authState = "";

	public static event Action<APIMeResponse>? UserAuthenticated;
	public static event Action? AskForAuthentication;

	public static APIMeResponse CurrentUserInfo { get; private set; }

	private static MobileAuthData _authData;
	private const string AuthDataPath = "user://auth2";

	public static async void SetupClient()
	{
		_authData = ReadAuthData();

		if (_authData.Token == null)
		{
			AskForAuthentication?.Invoke();
		}
		else
		{
			await LoginWithAuthToken(_authData.Token!);
		}
	}

	private static MobileAuthData ReadAuthData()
	{
		if (!FileAccess.FileExists(AuthDataPath)) return default;

		using FileAccess? access = FileAccess.Open(AuthDataPath, FileAccess.ModeFlags.Read);
		if (access == null)
		{
			PT.PrintErr("Could not open auth data: ", FileAccess.GetOpenError());
			return default;
		}

		try
		{
			MobileAuthData auth = JsonSerializer.Deserialize(access.GetAsText(), MobileAuthDataGenerationContext.Default.MobileAuthData);
			PT.Print("Existing auth data exists, using");
			return auth;
		}
		catch (JsonException ex)
		{
			PT.PrintErr("Auth data is damaged: ", ex.Message);
			return default;
		}
	}

	private static void SaveAuthData()
	{
		// The app can be killed at any time, so the old file is only replaced by a complete one
		string tempPath = AuthDataPath + ".tmp";
		using (FileAccess? authData = FileAccess.Open(tempPath, FileAccess.ModeFlags.Write))
		{
			if (authData == null)
			{
				PT.PrintErr("Could not save auth data: ", FileAccess.GetOpenError());
				return;
			}
			authData.StoreString(JsonSerializer.Serialize(_authData, MobileAuthDataGenerationContext.Default.MobileAuthData));
			authData.Close();
		}

		Error error = DirAccess.RenameAbsolute(tempPath, AuthDataPath);
		if (error != Error.Ok) PT.PrintErr("Could not save auth data: ", error);
	}

	public static void Logout()
	{
		PolyAPI.ClearAuthToken();
		_authData = new();
		CurrentUserInfo = default;
		if (FileAccess.FileExists(AuthDataPath))
		{
			DirAccess.RemoveAbsolute(AuthDataPath);
		}
		AskForAuthentication?.Invoke();
	}

	public static void StartMobileAuth()
	{
		_authState = Guid.NewGuid().ToString();
		OS.ShellOpen(Globals.MainEndpoint.PathJoin("/auth/mobile?state=" + _authState));
	}

	/// <summary>
	/// Log in with the code of a login link, tells the user if it does not work
	/// </summary>
	public static async Task LoginWithCodeAndState(string code, string state)
	{
		try
		{
			using HttpResponseMessage response = await _client.PostAsJsonAsync(Globals.ApiEndpoint.PathJoin("/v1/mobile/token"), new APIMobileTokenRequest()
			{
				Code = code,
				State = state
			}, APIGenerationContext.Default.APIMobileTokenRequest);
			response.EnsureSuccessStatusCode();

			APIMobileTokenResponse tokenRes = await PTHttpClient.ReadJsonAsync(response.Content, APIGenerationContext.Default.APIMobileTokenResponse);
			if (!tokenRes.Success) throw new AuthenticationException("The login code was not accepted");

			await LoginWithAuthToken(tokenRes.Token);
		}
		catch (Exception ex)
		{
			PT.PrintErr(ex);
			OS.Alert("Something went wrong, please try again.", "Authentication Failure");

			// Whoever is logged in already stays logged in
			if (_authData.Token == null)
			{
				AskForAuthentication?.Invoke();
			}
		}
	}

	public static async Task LoginWithAuthToken(string userToken)
	{
		PolyAPI.SetAuthToken(userToken);
		try
		{
			APIMeResponse me = await PolyAPI.GetCurrentUser();

			_authData.Username = me.Username;
			_authData.Token = userToken;
			_authData.UserID = me.Id;
			SaveAuthData();
			PT.Print("Hello!! ", me.Username);

			CurrentUserInfo = me;
			UserAuthenticated?.Invoke(me);
		}
		catch (Exception ex)
		{
			if (OS.IsDebugBuild())
			{
				OS.Alert($"{ex}", "Authentication Failure");
			}
			else
			{
				OS.Alert("Your session has expired, please log back in again.", "Authentication Failure");
			}
			AskForAuthentication?.Invoke();
		}
	}
}


[JsonSerializable(typeof(MobileAuthData))]
internal partial class MobileAuthDataGenerationContext : JsonSerializerContext { }

public struct MobileAuthData
{
	[JsonInclude]
	public string Token { get; set; }

	[JsonInclude]
	public int UserID { get; set; }

	[JsonInclude]
	public string Username { get; set; }
}
