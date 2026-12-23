// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Datamodel;
using Polytoria.Shared;
using Polytoria.Utils;
using System.Collections.Generic;

namespace Polytoria.Tests;

public class UILayoutTest
{
	private static readonly Vector2 ParentSize = new(400, 300);

	public UILayoutTest()
	{
		Globals.UseNodes = false;
	}

	[Theory]
	[InlineData(DominantAxisEnum.Width, AspectRatioScaleTypeEnum.NoLimit, 2f, 200f, 100f)]
	[InlineData(DominantAxisEnum.Height, AspectRatioScaleTypeEnum.NoLimit, 2f, 150f, 300f)]
	[InlineData(DominantAxisEnum.Width, AspectRatioScaleTypeEnum.FitContainer, 2f, 200f, 100f)]
	[InlineData(DominantAxisEnum.Width, AspectRatioScaleTypeEnum.FitContainer, 0.5f, 150f, 300f)]
	[InlineData(DominantAxisEnum.Height, AspectRatioScaleTypeEnum.FitMaxSize, 0.5f, 200f, 100f)]
	public void AspectRatio_ConstrainsSize(DominantAxisEnum axis, AspectRatioScaleTypeEnum scaleType, float ratio, float width, float height)
	{
		UIAspectRatioRestraint restraint = new() { DominantAxis = axis, ScaleType = scaleType, AspectRatio = ratio };

		Assert.Equal(new Vector2(width, height), restraint.Constrain(new Vector2(200, 300), ParentSize));
	}

	[Theory]
	[InlineData(0f)]
	[InlineData(float.NaN)]
	[InlineData(float.PositiveInfinity)]
	public void AspectRatio_WithoutUsableRatio_KeepsSize(float ratio)
	{
		UIAspectRatioRestraint restraint = new() { AspectRatio = ratio };

		Assert.Equal(new Vector2(200, 300), restraint.Constrain(new Vector2(200, 300), ParentSize));
	}

	[Fact]
	public void AspectRatio_RaisesPropertyChanged()
	{
		UIAspectRatioRestraint restraint = new();
		List<string> changed = [];
		restraint.PropertyChanged.Connect<string>(changed.Add);

		restraint.AspectRatio = 2;
		restraint.AspectRatio = 2;

		Assert.Equal([nameof(UIAspectRatioRestraint.AspectRatio)], changed);
	}

	[Fact]
	public void FindLargestSize_GuessDoesNotChangeResult()
	{
		foreach (int largest in (int[])[0, 1, 2, 23, 24, 255, 256, 257, 511, 512])
		{
			for (int guess = 0; guess <= 512; guess++)
			{
				Assert.Equal(largest, TextUtils.FindLargestSize(size => size <= largest, guess));
			}
		}
	}

	[Theory]
	[InlineData(24, 24, 2)]
	[InlineData(24, 25, 2)]
	[InlineData(24, 23, 4)]
	[InlineData(512, 512, 1)]
	public void FindLargestSize_CloseGuessNeedsFewMeasurements(int largest, int guess, int expected)
	{
		int measurements = 0;

		TextUtils.FindLargestSize(size => { measurements++; return size <= largest; }, guess);

		Assert.Equal(expected, measurements);
	}
}
