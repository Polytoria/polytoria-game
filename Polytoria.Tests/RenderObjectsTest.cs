// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Datamodel;
using Polytoria.Datamodel.Data;
using Polytoria.Shared;
using Polytoria.Utils.DTOs;
using System;
using System.Collections.Generic;

namespace Polytoria.Tests;

public class RenderObjectsTest : WorldTest
{

	[Fact]
	public void MovePoint_KeepsPointCountAndValue()
	{
		ColorSeries colors = ColorSeries.New(new Color(1, 0, 0), new Color(0, 0, 1));
		colors.MovePoint(0, 0.25f);
		Assert.Equal([0.25f, 1f], colors.GetOffsets());
		Assert.Equal(new Color(1, 0, 0), colors.GetColor(0));

		NumberSeries numbers = NumberSeries.New(3, 7);
		numbers.MovePoint(0, 0.25f);
		Assert.Equal([0.25f, 1f], numbers.GetOffsets());
		Assert.Equal([3f, 7f], numbers.GetValues());
	}

	[Fact]
	public void MovePoint_PastAnotherPoint_SortsByOffset()
	{
		NumberSeries numbers = NumberSeries.New(3, 7);
		numbers.AddPoint(0.5f, 5);
		numbers.MovePoint(0, 0.75f);

		Assert.Equal([0.5f, 0.75f, 1f], numbers.GetOffsets());
		Assert.Equal([5f, 3f, 7f], numbers.GetValues());
	}

	[Fact]
	public void SetOffset_AtFirstPoint_StillInsertsForScripts()
	{
		NumberSeries numbers = NumberSeries.New(3, 7);
		numbers.SetOffset(0, 0.25f);

		Assert.Equal([0f, 0.25f, 1f], numbers.GetOffsets());
		Assert.Equal([3f, 0f, 7f], numbers.GetValues());
	}

	[Fact]
	public void Lerp_FirstPointsShareOffset_ReturnsFirstPoint()
	{
		NumberSeries numbers = NumberSeries.New(3, 7);
		numbers.AddPoint(0, 5);
		Assert.Equal(numbers.GetValue(0), numbers.Lerp(0));
		Assert.Equal(7, numbers.Lerp(1));

		ColorSeries colors = ColorSeries.New(new Color(1, 0, 0), new Color(0, 0, 1));
		colors.AddPoint(0, new Color(0, 1, 0));
		Assert.Equal(colors.GetColor(0), colors.Lerp(0));
	}

	[Fact]
	public void SeriesDto_RoundTrip_KeepsPoints()
	{
		NumberSeries numbers = NumberSeries.New(3, 7);
		numbers.AddPoint(0.5f, 5);
		NumberSeries copy = new NumberSeriesDto(numbers).ToNumberSeries();

		Assert.Equal(numbers.GetOffsets(), copy.GetOffsets());
		Assert.Equal(numbers.GetValues(), copy.GetValues());
	}

	[Fact]
	public void Highlight_CoversObjectsUpToNextActiveHighlight()
	{
		Part outer = World.New<Part>(World.Environment);
		Part inner = World.New<Part>(outer);
		Part leaf = World.New<Part>(inner);
		Highlight outerHighlight = World.New<Highlight>(outer);
		Highlight firstHighlight = World.New<Highlight>(inner);
		Highlight secondHighlight = World.New<Highlight>(inner);
		firstHighlight.Enabled = false;
		secondHighlight.Enabled = false;
		Assert.Equal([outer, inner, leaf], GetTargets(outerHighlight));

		secondHighlight.Enabled = true;
		Assert.Equal([outer], GetTargets(outerHighlight));
		Assert.Equal([inner, leaf], GetTargets(secondHighlight));

		// The first one wins if an object has several
		firstHighlight.Enabled = true;
		Assert.Equal([inner, leaf], GetTargets(firstHighlight));
		Assert.Empty(GetTargets(secondHighlight));

		HashSet<Instance> GetTargets(Highlight highlight)
		{
			return highlight.GetValidTargets(Highlight.GetActiveHighlights([outerHighlight, firstHighlight, secondHighlight]));
		}
	}

	/// <summary>
	/// Moves particles like the process shader of ParticleProcessMaterial, with accelerations in random directions
	/// </summary>
	[Theory]
	[InlineData(0f, 9.8f, 1f, 1f / 30f)]
	[InlineData(20f, 0f, 3f, 1f / 30f)]
	[InlineData(5f, 40f, 0.11f, 1f / 30f)]
	[InlineData(12f, 25f, 6f, 1f / 30f)]
	[InlineData(12f, 25f, 1f, 0.3f)]
	public void ParticleTravel_StaysWithinLimit(float speed, float acceleration, float lifetime, float delta)
	{
		float limit = Particles.GetMaxTravel(speed, acceleration, lifetime, delta);
		Random random = new(1);
		float furthest = 0;

		for (int particle = 0; particle < 200; particle++)
		{
			// The first one accelerates straight ahead, which is the worst case
			Vector3 direction = RandomDirection(random);
			Vector3 velocity = direction * speed;
			Vector3 position = Vector3.Zero;
			for (float age = 0; age < lifetime; age += delta)
			{
				velocity += (particle == 0 ? direction : RandomDirection(random)) * acceleration * delta;
				position += velocity * delta;
			}
			furthest = Math.Max(furthest, position.Length());
		}

		Assert.InRange(furthest, limit * 0.5f, limit * 1.001f);
	}

	private static Vector3 RandomDirection(Random random)
	{
		return new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f).Normalized();
	}
}
