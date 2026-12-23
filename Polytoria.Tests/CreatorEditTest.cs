// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Creator;
using Polytoria.Datamodel;
using Polytoria.Datamodel.Creator;
using Polytoria.Shared;
using System;
using System.Linq;

namespace Polytoria.Tests;

public class CreatorEditTest : WorldTest
{

	[Fact]
	public void ChangeValue_KeepsValuesWhenTheViewFails()
	{
		Folder folder = CreateFolder(World.Environment, "Before");
		ChangeValueCommand<Folder, string> command = new("Rename", [folder], ["Before"], "After",
			(target, name) => target.Name = name,
			_ => throw new InvalidOperationException("The row is gone"));

		command.Apply();
		Assert.Equal("After", folder.Name);

		command.Revert();
		Assert.Equal("Before", folder.Name);
	}

	[Theory]
	[InlineData("ABCD", "CD", 0, "CDAB")]
	[InlineData("ABCD", "AB", 4, "CDAB")]
	[InlineData("ABCD", "BC", 2, "ABCD")]
	[InlineData("ABCDE", "AD", 2, "BADCE")]
	[InlineData("ABCDE", "ACE", 3, "BACED")]
	public void Reparent_MovesWithinParent(string children, string moved, int index, string expected)
	{
		Folder parent = CreateFolder(World.Environment, "Parent", children);
		ReparentInstancesCommand command = new(new CreatorSelections(), Find(parent, moved), parent, index);

		command.Apply();
		Assert.Equal(expected, GetOrder(parent));

		command.Revert();
		Assert.Equal(children, GetOrder(parent));

		command.Apply();
		Assert.Equal(expected, GetOrder(parent));
	}

	[Fact]
	public void Reparent_MovesFromSeveralParents()
	{
		Folder target = CreateFolder(World.Environment, "Target", "ABC");
		Folder other = CreateFolder(World.Environment, "Other", "XYZ");
		Instance[] moved = [.. Find(target, "A"), .. Find(other, "XZ")];
		ReparentInstancesCommand command = new(new CreatorSelections(), moved, target, 2);

		command.Apply();
		Assert.Equal("BAXZC", GetOrder(target));
		Assert.Equal("Y", GetOrder(other));

		command.Revert();
		Assert.Equal("ABC", GetOrder(target));
		Assert.Equal("XYZ", GetOrder(other));
	}

	[Fact]
	public void GetRoots_LeavesOutWhatMovesWithAnAncestor()
	{
		Model model = World.New<Model>(World.Environment);
		Part child = World.New<Part>(model);
		Part grandchild = World.New<Part>(child);
		Part inFolder = World.New<Part>(CreateFolder(model, "Folder"));

		Assert.Equal([model], Gizmos.GetRoots([grandchild, model, child]));
		Assert.Equal([child], Gizmos.GetRoots([child, grandchild]));
		Assert.Equal([inFolder, model], Gizmos.GetRoots([inFolder, model]));
	}

	private Folder CreateFolder(Instance parent, string name, string children = "")
	{
		Folder folder = World.New<Folder>(parent);
		// Objects are compared by ID, which only a world with a network gives them
		folder.ObjectID = Guid.NewGuid().ToString();
		folder.Name = name;
		foreach (char child in children) CreateFolder(folder, child.ToString());
		return folder;
	}

	private static Instance[] Find(Instance parent, string names) => [.. names.Select(name => parent.FindChild(name.ToString())!)];

	private static string GetOrder(Instance parent) => string.Concat(parent.Children.Select(child => child.Name));
}
