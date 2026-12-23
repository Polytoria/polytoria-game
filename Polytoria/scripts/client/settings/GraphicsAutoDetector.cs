// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Shared;
using Polytoria.Utils;
using System;
using System.Linq;

using Polytoria.Shared.Settings;

namespace Polytoria.Client.Settings;

public static class GraphicsAutoDetector
{
	public static GraphicsPreset Detect()
	{
		return Detect(OS.GetProcessorCount(), RenderingServer.GetVideoAdapterName(), Globals.IsMobileBuild);
	}

	public static GraphicsPreset Detect(int cores, string gpuName, bool isMobile)
	{
		string gpu = NormalizeName(gpuName);
		int score = 0;

		if (cores <= 2) score -= 2;
		else if (cores <= 4) score -= 1;
		else if (cores >= 8) score += 1;

		if (isMobile) score -= 2;

		if (ContainsAny(gpu, "intel hd", "intel uhd", "vega 3", "vega 8")) score -= 3;
		else if (ContainsAny(gpu, "iris xe", "radeon graphics", "apple m1", "apple m2")) score -= 1;
		else if (ContainsAny(gpu, "rtx", "rx 6", "rx 7", "arc a", "apple m3", "apple m4")) score += 2;

		return score switch
		{
			<= -3 => GraphicsPreset.Low,
			<= 0 => GraphicsPreset.Medium,
			// Ultra stays opt-in, the name alone does not tell a laptop GPU from a desktop one
			_ => GraphicsPreset.High
		};
	}

	/// <summary>
	/// Turns names such as "Intel(R) UHD Graphics" into "Intel UHD Graphics"
	/// </summary>
	private static string NormalizeName(string name)
	{
		string plain = name
			.Replace("(R)", " ", StringComparison.OrdinalIgnoreCase)
			.Replace("(TM)", " ", StringComparison.OrdinalIgnoreCase);
		return TextUtils.CollapseSpaces(plain);
	}

	private static bool ContainsAny(string text, params string[] values)
	{
		return values.Any(v => text.Contains(v, StringComparison.OrdinalIgnoreCase));
	}
}
