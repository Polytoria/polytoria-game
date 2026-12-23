// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Client.Settings;
using Polytoria.Shared.Settings;

namespace Polytoria.Tests;

public class GraphicsSettingsTest
{
	[Theory]
	[InlineData("Intel(R) UHD Graphics 620")]
	[InlineData("Intel(R) HD Graphics 4000")]
	[InlineData("AMD Radeon(TM) Vega 8 Graphics")]
	public void WeakIntegratedGpu_SelectsLowerPresets(string gpu)
	{
		Assert.Equal(GraphicsPreset.Medium, GraphicsAutoDetector.Detect(8, gpu, false));
		Assert.Equal(GraphicsPreset.Low, GraphicsAutoDetector.Detect(4, gpu, false));
	}

	[Theory]
	[InlineData("AMD Radeon(TM) Graphics")]
	[InlineData("AMD Radeon (TM) Graphics")]
	[InlineData("Intel(R) Iris(R) Xe Graphics")]
	[InlineData("Apple M1")]
	public void IntegratedGpu_SelectsMedium(string gpu)
	{
		Assert.Equal(GraphicsPreset.Medium, GraphicsAutoDetector.Detect(8, gpu, false));
	}

	[Theory]
	[InlineData("NVIDIA GeForce RTX 3080")]
	[InlineData("AMD Radeon RX 6700 XT (RADV NAVI22)")]
	[InlineData("Intel(R) Arc(TM) A770 Graphics")]
	public void DedicatedGpu_SelectsHigh(string gpu)
	{
		Assert.Equal(GraphicsPreset.High, GraphicsAutoDetector.Detect(4, gpu, false));
		Assert.Equal(GraphicsPreset.High, GraphicsAutoDetector.Detect(16, gpu, false));
	}

	[Theory]
	[InlineData(8, false, GraphicsPreset.High)]
	[InlineData(4, false, GraphicsPreset.Medium)]
	[InlineData(8, true, GraphicsPreset.Medium)]
	[InlineData(4, true, GraphicsPreset.Low)]
	public void UnknownGpu_UsesCoresAndPlatform(int cores, bool isMobile, GraphicsPreset expected)
	{
		Assert.Equal(expected, GraphicsAutoDetector.Detect(cores, "", isMobile));
	}
}
