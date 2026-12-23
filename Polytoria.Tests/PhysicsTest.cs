// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Datamodel;
using Polytoria.Shared;
using System.Collections.Generic;

namespace Polytoria.Tests;

public class PhysicsTest : WorldTest
{

	private Weld CreateWeld(Part part0, Part part1)
	{
		Weld weld = World.New<Weld>(World.Environment);
		weld.Part0 = part0;
		weld.Part1 = part1;
		return weld;
	}

	[Fact]
	public void Weld_IsRegisteredForBothParts()
	{
		Part part0 = World.New<Part>(World.Environment);
		Part part1 = World.New<Part>(World.Environment);
		Weld weld = CreateWeld(part0, part1);

		Assert.Equal([weld], Weld.GetWeldsFor(part0));
		Assert.Equal([weld], Weld.GetWeldsFor(part1));

		weld.Break();

		Assert.Empty(Weld.GetWeldsFor(part0));
		Assert.Empty(Weld.GetWeldsFor(part1));
	}

	[Fact]
	public void Weld_StaysConnectedWhenPartIsMoved()
	{
		Folder folder = World.New<Folder>(World.Environment);
		Part part0 = World.New<Part>(World.Environment);
		Part part1 = World.New<Part>(World.Environment);
		Weld weld = CreateWeld(part0, part1);

		part1.Parent = folder;

		Assert.Same(part1, weld.Part1);
		Assert.True(weld.Enabled);
		Assert.Equal([weld], Weld.GetWeldsFor(part1));
	}

	[Fact]
	public void Weld_LetsGoOfDeletedPart()
	{
		Part part0 = World.New<Part>(World.Environment);
		Part part1 = World.New<Part>(World.Environment);
		Weld weld = CreateWeld(part0, part1);

		part1.Delete();

		Assert.Null(weld.Part0);
		Assert.Null(weld.Part1);
		Assert.Empty(Weld.GetWeldsFor(part0));
	}

	[Fact]
	public void BodyRotation_SetQuaternionReportsTargetRotation()
	{
		BodyRotation rotation = World.New<BodyRotation>(World.Environment);
		List<string> changed = [];
		rotation.PropertyChanged.Connect(changed.Add);

		rotation.SetQuaternion(Quaternion.FromEuler(new(0, Mathf.Pi / 2, 0)));

		Assert.Equal([nameof(BodyRotation.TargetRotation)], changed);
		Assert.Equal(90, rotation.TargetRotation.Y, 0.001f);
	}
}
