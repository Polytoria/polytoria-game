// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Datamodel;
using Polytoria.Shared;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Polytoria.Tests;

public class DatamodelTest
{
	public World World = null!;

	public DatamodelTest()
	{
		Globals.UseNodes = false;
		World = new();
		World.InitEntry();
		World.Setup();
	}

	[Fact]
	public void SetStaticName_ShouldFail()
	{
		Assert.Throws<InvalidOperationException>(() => World.Name = "Should not be possible");
		Assert.Throws<InvalidOperationException>(() => World.Environment.Name = "Should not");
	}

	[Fact]
	public async Task Test_InstanceFunctions()
	{
		var part = World.New<Part>(World.Environment);
		part.Name = "Part1";

		// Test creation
		Assert.Equal("Part1", part.Name);
		Assert.Equal(World.Environment, part.Parent);

		// Test tagging
		part.AddTag("TagTest");
		Assert.Contains("TagTest", part.Tags);
		part.RemoveTag("TagTest");
		Assert.DoesNotContain("TagTest", part.Tags);

		// Part1
		// * Part2
		// * Part3
		var part2 = World.New<Part>();
		part2.Name = "Part2";
		part2.Parent = part;
		part2.AddTag("Tag2");

		var part3 = World.New<Part>();
		part3.Name = "Part3";
		part3.Parent = part;
		part3.AddTag("Tag3");

		Assert.Equal("Part2", part2.Name);
		Assert.Equal(part, part2.Parent);

		// Find child of part2
		Assert.Equal(part2, part.FindChild("Part2"));
		Assert.Equal(part2, await part.WaitChild("Part2"));
		Assert.Equal(part2, part.FindChildByClass("Part"));
		Assert.Equal(part2, part.FindChildWithTag("Tag2"));

		// Check get children with tag2
		Assert.True(part.GetChildrenWithTag("Tag2").SequenceEqual([part2]));

		Assert.Equal(part, part2.FindAncestorByClass("Part"));

		// Check null
		Assert.Null(part.FindChild("DoesntExist"));
		Assert.Null(part.FindChildByClass("Mesh"));
		Assert.Null(part.FindChildWithTag("Tag"));

		part.Delete();
		Assert.True(part.IsDeleted);
		Assert.True(part2.IsDeleted);
		Assert.True(part3.IsDeleted);
	}

	[Fact]
	public void Test_NameEnforcement()
	{
		// Environment
		// * Part
		// * Part2
		var part = World.New<Part>();
		part.Name = "Part";
		part.Parent = World.Environment;

		var part2 = World.New<Part>();
		part2.Name = "Part";
		part2.Parent = World.Environment;

		// Check name reenforcement
		Assert.Equal("Part", part.Name);
		Assert.Equal("Part2", part2.Name);

		part.Delete();
		part2.Delete();
	}

	[Fact]
	public void DescendantQueriesPreserveOrderAndReturnIndependentSnapshots()
	{
		Folder root = World.New<Folder>(World.Environment);
		Folder a = World.New<Folder>(root);
		Folder b = World.New<Folder>(root);
		IntValue first = World.New<IntValue>(a);
		Folder nested = World.New<Folder>(a);
		IntValue last = World.New<IntValue>(nested);
		a.AddTag("Active");
		last.AddTag("Active");
		b.AddTag("Active");

		Instance[] snapshot = root.GetDescendants();
		// In the node-free test world, ObjectIDs are empty. Compare identities.
		Assert.Equal<Instance>([a, first, nested, last, b], snapshot, ReferenceEquals);
		Assert.Equal<Instance>([a, last, b], root.GetDescendantsWithTag("Active"), ReferenceEquals);
		Assert.Equal<Instance>([a, b], root.GetChildrenWithTag("Active"), ReferenceEquals);
		Assert.Equal<Instance>([a, b], root.GetChildrenOfClass("Folder"), ReferenceEquals);
		Assert.Equal<Instance>([a, b], root.GetChildrenOfClass<Folder>(), ReferenceEquals);
		Assert.Equal<Instance>([first], a.GetChildrenOfClass("IntValue"), ReferenceEquals);
		Assert.Equal<Instance>([nested], a.GetChildrenOfClass<Folder>(), ReferenceEquals);
		Assert.Equal<Instance>([first, nested], a.GetChildrenOfClass<Instance>(), ReferenceEquals);
		Assert.Empty(a.GetChildrenOfClass("Instance"));
		Assert.Empty(b.GetChildrenOfClass<Folder>());
		Assert.Empty(root.GetDescendantsWithTag("active"));
		Assert.Empty(last.GetDescendants());
		Assert.Same(a, root.FindChildWithTag("Active"));
		Assert.Same(first, a.FindChildByClass("IntValue"));
		Assert.Null(root.FindChildByClass("IntValue"));

		last.Parent = b;
		Assert.Equal<Instance>([a, first, nested, last, b], snapshot, ReferenceEquals);
		Assert.Equal<Instance>([a, first, nested, b, last], root.GetDescendants(), ReferenceEquals);
		snapshot[0] = last;
		Assert.Same(a, root.GetDescendants()[0]);
	}

	[Fact]
	public void PathLookupTracksRenamesAndReparenting()
	{
		Folder root = World.New<Folder>(World.Environment);
		Folder branch = World.New<Folder>(root);
		IntValue leaf = World.New<IntValue>(branch);
		branch.Name = "Å b-3_";
		leaf.Name = "名";
		Assert.Same(branch, root.FindDescendant("Å b-3_"));
		Assert.Same(leaf, root.FindDescendant("Å b-3_.名"));
		Assert.Same(leaf, branch.FindChild<IntValue>("名"));
		Assert.Throws<InvalidCastException>(() => branch.FindChild<Folder>("名"));
		Assert.Null(root.FindDescendant("Å b-3_..名"));
		Assert.Null(root.FindDescendant(".Å b-3_"));
		Assert.Null(root.FindDescendant("Å b-3_."));
		Assert.Null(root.FindDescendant(""));
		Assert.Null(root.FindDescendant("Å B-3_.名"));

		leaf.Name = "New.%Name";
		Assert.Null(root.FindDescendant("Å b-3_.名"));
		Assert.Same(leaf, root.FindDescendant("Å b-3_.NewName"));
		leaf.Parent = root;
		Assert.Null(root.FindDescendant("Å b-3_.NewName"));
		Assert.Same(leaf, root.FindChild<IntValue>("NewName"));
		leaf.Delete();
		Assert.Null(root.FindChild<IntValue>("NewName"));
	}

	[Fact]
	public void DuplicateNamesInTemporaryAndLegacyLookupsKeepFirstOwner()
	{
		Folder branch = World.New<Folder>(World.TemporaryContainer);
		Folder a = World.New<Folder>(branch);
		Folder b = World.New<Folder>(branch);
		a.LegacyName = "same";
		b.LegacyName = "same";
		Assert.Same(a, branch.FindChild("same"));
		Assert.Same(a, branch.FindChild<Folder>("same"));
		Assert.Same(a, branch.LegacyFindChild("same"));
		a.Parent = World.Environment;
		Assert.Same(b, branch.FindChild("same"));
		Assert.Same(b, branch.LegacyFindChild("same"));
		b.Parent = World.Environment;
		Assert.Null(branch.FindChild("same"));
		Assert.Null(branch.LegacyFindChild("same"));
		Assert.Equal("same2", b.Name);
		Assert.Same(a, World.Environment.LegacyFindChild("same"));
		a.Delete();
		Assert.Same(b, World.Environment.LegacyFindChild("same"));
	}

	[Fact]
	public void ObjectSignalsPreserveIdentityAndDisconnectOnDeletion()
	{
		Folder parent = World.New<Folder>(World.Environment);
		List<string> events = [];
		parent.ChildAdded.Connect<Instance>(child => events.Add("added " + child.Name));
		parent.ChildDeleting.Connect<Instance>(child => events.Add("deleting " + child.Name));
		parent.ChildRemoved.Connect<Instance>(child => events.Add("removed " + child.Name));
		parent.ChildDeleted.Connect<Instance>(child => events.Add("deleted " + child.Name));
		Folder leaf = World.New<Folder>(parent);
		Assert.Same(leaf.Shared, leaf.Shared);
		Assert.NotSame(leaf.Shared, parent.Shared);
		leaf.TagAdded.Connect<string>(tag => events.Add("tag " + tag));
		leaf.TagRemoved.Connect<string>(tag => events.Add("untag " + tag));
		leaf.Renamed.Connect(() => events.Add("renamed"));
		leaf.Destroying.Connect(() => events.Add("destroying"));
		leaf.PropertyChanged.Connect<string>(name => events.Add("changed " + name));
		leaf.Tags = ["tag1", "tag2", "tag1"];
		leaf.Tags = ["tag2"];
		leaf.Name = "child";
		leaf.Delete();
		leaf.TagAdded.InvokeOne("ignored");
		leaf.PropertyChanged.InvokeOne("ignored");
		leaf.Destroying.Invoke();
		Assert.Equal([
			"added Folder", "tag tag1", "tag tag2", "changed Tags", "untag tag1", "changed Tags",
			"renamed", "changed Name", "destroying", "deleting child", "removed child", "deleted child"
		], events);
	}

	[Fact]
	public void NetworkPathReflectsAncestorsAndNonInstancePrefixes()
	{
		Folder parent = World.New<Folder>(World.Environment);
		Folder leaf = World.New<Folder>(parent);
		NetworkedObject endpoint = new() { Name = "Endpoint", NetworkParent = leaf };
		Assert.Equal($"{World.Name}.Environment.Folder.Folder.+Endpoint", endpoint.NetworkPath);
		Assert.Same(endpoint, leaf.FindNonInstanceChild("Endpoint"));
		parent.Name = "Renamed";
		Assert.Equal($"{World.Name}.Environment.Renamed.Folder.+Endpoint", endpoint.NetworkPath);
		leaf.Parent = null;
		Assert.Equal("Folder.+Endpoint", endpoint.NetworkPath);
		endpoint.NetworkParent = null;
		Assert.Equal("+Endpoint", endpoint.NetworkPath);
		Assert.Null(leaf.FindNonInstanceChild("Endpoint"));
	}
}
