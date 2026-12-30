// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Client.Settings;
#if CREATOR
#endif
using Polytoria.Shared.Settings;
using System;
using System.Collections.Generic;

namespace Polytoria.Shared;

public static class EngineLaunchArgs
{
	public static string[] Resolve(string[] args)
	{
		Dictionary<string, string> flags = CommandLineArgs.Parse(args);

		// Ignore if args already contains rendering options
		if (flags.ContainsKey("rendering-method") || flags.ContainsKey("rendering-driver") || flags.ContainsKey("headless"))
			return args;

		try
		{
			string? renderingMethod = GetRenderingMethodName(LoadRenderingMethod());
			return renderingMethod == null ? args : ["--rendering-method", renderingMethod, .. args];
		}
		catch (Exception ex)
		{
			PT.PrintErr("Failed to resolve rendering method: ", ex);
			return args;
		}
	}

	private static RenderingMethodOption LoadRenderingMethod()
	{
		using ClientSettingsService settings = new();
		settings.Load();
		return settings.Get<RenderingMethodOption>(SharedSettingKeys.Graphics.RenderingMethod);
	}

	private static string? GetRenderingMethodName(RenderingMethodOption option)
	{
		return option switch
		{
			RenderingMethodOption.Standard => "forward_plus",
			RenderingMethodOption.Performance => "mobile",
			RenderingMethodOption.Compatibility => "gl_compatibility",
			_ => null
		};
	}
}
