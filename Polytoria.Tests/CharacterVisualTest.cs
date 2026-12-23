// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Datamodel;
using Polytoria.Shared;
using Polytoria.Shared.Misc;
using System.Collections.Generic;

namespace Polytoria.Tests;

public class CharacterVisualTest
{
	private const float Fov = 70;

	public CharacterVisualTest()
	{
		Globals.UseNodes = false;
	}

	[Fact]
	public void ScreenBounds_SmallCharactersKeepDefaultBox()
	{
		Aabb expected = new(new Vector3(-3, -3.5f, -3), new Vector3(6, 9, 6));

		Assert.Equal(expected, CharacterVisibility.ScreenBounds(Vector3.One));
		Assert.Equal(expected, CharacterVisibility.ScreenBounds(Vector3.One * 0.5f));
	}

	[Fact]
	public void ScreenBounds_GrowsUpFromTheFeet()
	{
		Aabb bounds = CharacterVisibility.ScreenBounds(new Vector3(2, 5, 1));

		// The mesh of an unscaled character spans from -3 to about 3
		Assert.True(bounds.HasPoint(new Vector3(0, -3, 0)));
		Assert.True(bounds.HasPoint(new Vector3(5.9f, -3 + 6 * 5, 2.9f)));
		Assert.InRange(bounds.Position.Y, -6, -3);
	}

	[Fact]
	public void UpdateInterval_GrowsWithDistance()
	{
		double near = CharacterVisibility.UpdateInterval(Vector3.One, 10, Fov);
		double medium = CharacterVisibility.UpdateInterval(Vector3.One, 50, Fov);
		double far = CharacterVisibility.UpdateInterval(Vector3.One, 200, Fov);

		Assert.Equal(0, near);
		Assert.InRange(medium, 0.001, 1 / 30.0);
		Assert.InRange(far, medium + 0.001, 1 / 15.0);
	}

	[Fact]
	public void UpdateInterval_DependsOnApparentSize()
	{
		Assert.Equal(0, CharacterVisibility.UpdateInterval(Vector3.One, 0, Fov));
		// A giant and a zoomed in character both fill the screen at a distance
		Assert.Equal(0, CharacterVisibility.UpdateInterval(Vector3.One * 10, 200, Fov));
		Assert.Equal(0, CharacterVisibility.UpdateInterval(Vector3.One, 200, 5));
	}

	[Fact]
	public void CurrentState_NotifiesModelOnlyOnChange()
	{
		StateRecorder model = new();
		int propertyChanges = 0;
		model.PropertyChanged.Connect(_ => propertyChanges++);

		model.CurrentState = CharacterModel.CharacterModelStateEnum.Idle;
		model.CurrentState = CharacterModel.CharacterModelStateEnum.Running;
		model.CurrentState = CharacterModel.CharacterModelStateEnum.Running;
		model.SetState(CharacterModel.CharacterModelStateEnum.Jumping);

		Assert.Equal([CharacterModel.CharacterModelStateEnum.Running, CharacterModel.CharacterModelStateEnum.Jumping], model.States);
		Assert.Equal(4, propertyChanges);
	}

	private sealed class StateRecorder : CharacterModel
	{
		public readonly List<CharacterModelStateEnum> States = [];

		public override void RecvStateValue(CharacterModelStateEnum state) => States.Add(state);
	}
}
