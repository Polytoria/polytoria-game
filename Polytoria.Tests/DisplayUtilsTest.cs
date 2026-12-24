// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Utils;

namespace Polytoria.Tests;

public class DisplayUtilsTest
{
	[Theory]
	[InlineData("X11", 1.25f, 1f)]
	[InlineData("Windows", 1.5f, 1f)]
	[InlineData("Wayland", 1.25f, 1.25f)]
	[InlineData("macOS", 2f, 2f)]
	public void ResolveUIScreenScale_OnlyIgnoresOsScaleOnX11AndWindows(string displayServerName, float reportedScale, float expected)
	{
		Assert.Equal(expected, DisplayUtils.ResolveUIScreenScale(displayServerName, reportedScale));
	}
}
