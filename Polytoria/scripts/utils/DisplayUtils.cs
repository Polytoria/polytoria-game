// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;

namespace Polytoria.Utils;

public static class DisplayUtils
{
	private const float UnscaledFactor = 1f;

	/// <summary>
	/// Returns the OS display scale that the UI should follow on the given screen.
	/// </summary>
	public static float GetUIScreenScale(int screenId)
	{
		return ResolveUIScreenScale(DisplayServer.GetName(), DisplayServer.ScreenGetScale(screenId));
	}

	/// <summary>
	/// Godot 4.8 started reporting the OS scale on X11 and Windows, where it was always 1 before.
	/// Ignore it there so the UI keeps its established size.
	/// </summary>
	public static float ResolveUIScreenScale(string displayServerName, float reportedScale)
	{
		return displayServerName is "X11" or "Windows" ? UnscaledFactor : reportedScale;
	}
}
