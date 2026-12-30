// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using System;
using System.IO;
using System.Runtime.CompilerServices;

namespace Polytoria.Shared.Settings;

public static class SettingsPaths
{
	// Must match application/config/custom_user_dir_name in project.godot
	private const string UserDirName = "PolytoriaClient";

	public static string UserDataDirectory => Globals.GDAvailable ? GetGodotUserDataDirectory() : GetDesktopUserDataDirectory();

	// Don't inline. Godot won't be available on start
	[MethodImpl(MethodImplOptions.NoInlining)]
	private static string GetGodotUserDataDirectory() => OS.GetUserDataDir();

	// Mirrors how Godot resolves the custom user directory on desktop platforms.
	internal static string GetDesktopUserDataDirectory()
	{
		string? root = OperatingSystem.IsWindows() ? System.Environment.GetEnvironmentVariable("APPDATA") : null;

		if (string.IsNullOrEmpty(root))
		{
			System.Environment.SpecialFolder folder = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
				? System.Environment.SpecialFolder.ApplicationData
				: System.Environment.SpecialFolder.LocalApplicationData;
			root = System.Environment.GetFolderPath(folder, System.Environment.SpecialFolderOption.DoNotVerify);
		}

		return Path.Combine(root, UserDirName);
	}
}
