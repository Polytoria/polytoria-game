// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Datamodel;
using Polytoria.Datamodel.Resources;
using Polytoria.Shared;
using Polytoria.Utils;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Polytoria.Tests;

public class InstanceTreeTest() : WorldTest(rooted: true)
{

	private Folder NewFolder(string name, Instance? parent = null)
	{
		Folder folder = World.New<Folder>(parent ?? World.Environment);
		folder.Name = name;
		return folder;
	}

	private static int CountDeleted(params Instance[] instances)
	{
		int deleted = 0;
		foreach (Instance instance in instances)
		{
			if (instance.IsDeleted) deleted++;
		}
		return deleted;
	}

	private static void AssertChildren(Instance parent, params Instance[] expected)
	{
		Instance[] children = parent.GetChildren();
		Assert.Equal(expected.Length, children.Length);
		for (int i = 0; i < expected.Length; i++)
		{
			Assert.Same(expected[i], children[i]);
			Assert.Equal(i, children[i].Index);
		}
	}

	// ---- Destroy ----

	[Fact]
	public void Destroy_FromOwnDestroyingHandler_RunsOnce()
	{
		Folder folder = NewFolder("Self");
		int destroying = 0, deleted = 0;
		folder.Destroying.Connect(() =>
		{
			destroying++;
			folder.DeleteNow();
		});
		folder.Deleted += () => deleted++;

		folder.DeleteNow();

		Assert.True(folder.IsDeleted);
		Assert.Equal(1, destroying);
		Assert.Equal(1, deleted);
	}

	[Fact]
	public void Destroy_InstancesDestroyingEachOther_RunsOncePerInstance()
	{
		Folder a = NewFolder("A");
		Folder b = NewFolder("B");
		int deletedA = 0, deletedB = 0;
		a.Destroying.Connect(b.DeleteNow);
		b.Destroying.Connect(a.DeleteNow);
		a.Deleted += () => deletedA++;
		b.Deleted += () => deletedB++;

		a.DeleteNow();

		Assert.Equal(2, CountDeleted(a, b));
		Assert.Equal((1, 1), (deletedA, deletedB));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void Destroy_ParentFromChildEvent_RunsOncePerInstance(bool fromChildDeleting)
	{
		Folder parent = NewFolder("Parent");
		Folder child = NewFolder("Child", parent);
		Folder sibling = NewFolder("Sibling", parent);
		int deletedParent = 0, deletedChild = 0;
		parent.Deleted += () => deletedParent++;
		child.Deleted += () => deletedChild++;

		if (fromChildDeleting) parent.ChildDeleting.Connect(_ => parent.DeleteNow());
		else child.Destroying.Connect(parent.DeleteNow);

		child.DeleteNow();

		Assert.Equal(3, CountDeleted(parent, child, sibling));
		Assert.Equal((1, 1), (deletedParent, deletedChild));
		Assert.Null(child.Parent);
		Assert.Null(World.Environment.FindChild("Parent"));
	}

	[Fact]
	public void Destroy_CanBeRepeatedAfterItFailed()
	{
		Folder folder = NewFolder("Holder");
		// Static classes refuse to be destroyed without force
		World.Teams.ParentOverride = folder;

		Assert.Throws<InvalidOperationException>(folder.DeleteNow);
		Assert.False(folder.IsDeleted);

		folder.ForceDelete();
		Assert.True(folder.IsDeleted);
	}

	[Fact]
	public void InstanceCount_IgnoresInstancesThatWereNeverCounted()
	{
		int count = World.InstanceCount;
		World.New<Folder>().DeleteNow();
		NewFolder("Counted").DeleteNow();
		Assert.Equal(count, World.InstanceCount);
	}

	// ---- Parenting ----

	[Fact]
	public void Parent_ChangedInTreeEntered_AddsOnlyToTheFinalParent()
	{
		Folder first = NewFolder("First");
		Folder second = NewFolder("Second");
		Folder child = NewFolder("Child");
		int added = 0;
		second.ChildAdded.Connect(_ => added++);
		child.TreeEntered.Connect(() => child.Parent = second);

		child.Parent = first;

		AssertChildren(first);
		AssertChildren(second, child);
		Assert.Equal(1, added);
	}

	[Fact]
	public void Parent_ChangedBackInTreeEntered_AddsOnce()
	{
		Folder first = NewFolder("First");
		Folder second = NewFolder("Second");
		Folder child = NewFolder("Child");
		int added = 0;
		bool moved = false;
		first.ChildAdded.Connect(_ => added++);
		child.TreeEntered.Connect(() =>
		{
			if (moved) return;
			moved = true;
			child.Parent = second;
			child.Parent = first;
		});

		child.Parent = first;

		AssertChildren(first, child);
		AssertChildren(second);
		Assert.Equal(1, added);
	}

	[Fact]
	public void Index_FollowsRemovedSiblings()
	{
		Folder parent = NewFolder("Parent");
		Folder a = NewFolder("A", parent), b = NewFolder("B", parent), c = NewFolder("C", parent), d = NewFolder("D", parent);
		AssertChildren(parent, a, b, c, d);

		b.Parent = World.Environment;
		Assert.Equal(1, c.Index);
		AssertChildren(parent, a, c, d);

		a.DeleteNow();
		AssertChildren(parent, c, d);

		Folder e = NewFolder("E", parent);
		AssertChildren(parent, c, d, e);

		e.DeleteNow();
		AssertChildren(parent, c, d);
	}

	[Fact]
	public void Index_RestoresOrderAfterConsecutiveRemovals()
	{
		Folder parent = NewFolder("Parent");
		Folder a = NewFolder("A", parent), b = NewFolder("B", parent), c = NewFolder("C", parent), d = NewFolder("D", parent);

		int indexA = a.Index;
		a.ParentOverride = World.TemporaryContainer;
		int indexB = b.Index;
		b.ParentOverride = World.TemporaryContainer;

		b.ParentOverride = parent;
		parent.MoveChild(b, indexB);
		a.ParentOverride = parent;
		parent.MoveChild(a, indexA);

		AssertChildren(parent, a, b, c, d);
	}

	[Fact]
	public void Children_MatchReferenceListWithWrongIndices()
	{
		Random random = new(5);
		Folder parent = NewFolder("Parent");
		List<Instance> expected = [];

		for (int step = 0; step < 3000; step++)
		{
			int action = random.Next(4);
			if (action == 0 || expected.Count == 0)
			{
				expected.Add(NewFolder("Child", parent));
			}
			else if (action == 1)
			{
				Instance removed = expected[random.Next(expected.Count)];
				expected.Remove(removed);
				removed.DeleteNow();
			}
			else if (action == 2)
			{
				Instance moved = expected[random.Next(expected.Count)];
				int index = random.Next(-2, expected.Count + 2);
				expected.Remove(moved);
				expected.Insert(Math.Clamp(index, 0, expected.Count), moved);
				parent.MoveChild(moved, index);
			}
			else
			{
				// A replicate can set any index on a client
				expected[random.Next(expected.Count)].Index = random.Next(-5, 50);
			}

			Assert.Equal(expected.Count, parent.Children.Count);
			for (int i = 0; i < expected.Count; i++) Assert.Same(expected[i], parent.Children[i]);
		}
	}

	[Fact]
	public void MoveChild_ClampsIndexAndIgnoresForeignChildren()
	{
		Folder parent = NewFolder("Parent");
		Folder a = NewFolder("A", parent), b = NewFolder("B", parent), c = NewFolder("C", parent);
		Folder foreign = NewFolder("C", NewFolder("Other"));

		parent.MoveChild(a, 999);
		AssertChildren(parent, b, c, a);

		parent.MoveChild(a, -1);
		AssertChildren(parent, a, b, c);

		parent.MoveChild(foreign, 0);
		AssertChildren(parent, a, b, c);
	}

	// ---- Names ----

	private static string OldEnforceName(string name)
	{
		return new string([.. name.Where(c => char.IsLetterOrDigit(c) || char.IsWhiteSpace(c) || c == '_' || c == '-')]);
	}

	[Theory]
	[InlineData("")]
	[InlineData("Part")]
	[InlineData("My Part_2-b")]
	[InlineData("a.b/c")]
	[InlineData("!?")]
	[InlineData("\u00C4rger \u0663")]
	[InlineData("x\uD83D\uDE00y")]
	[InlineData("a\0b\tc")]
	public void EnforceName_FiltersSymbols(string name)
	{
		Assert.Equal(OldEnforceName(name), name.EnforceName());
	}

	/// <summary>Smallest free number after the one in the name, found by trying every name</summary>
	private static string ExpectedName(string name, HashSet<string> taken)
	{
		if (!taken.Contains(name)) return name;

		string baseName = name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
		_ = int.TryParse(name[baseName.Length..], out int number);
		number = number > 0 ? number + 1 : 2;
		while (taken.Contains(baseName + number)) number++;
		return baseName + number;
	}

	[Fact]
	public void Names_GetTheSmallestFreeNumber()
	{
		string[] names = ["Part", "Part1", "Part2", "Part05", "Part10", "2", "Part 3", "Enemy5"];
		Random random = new(7);
		Folder parent = NewFolder("Parent");
		List<Instance> children = [];
		HashSet<string> taken = [];

		for (int step = 0; step < 20000; step++)
		{
			// Alternate between growing and shrinking
			bool grow = step / 500 % 2 == 0;
			int action = random.Next(4);

			if (children.Count == 0 || (grow ? action < 2 : action == 0))
			{
				string name = names[random.Next(names.Length)];
				Folder child = World.New<Folder>();
				child.Name = name;
				child.Parent = parent;
				Assert.Equal(ExpectedName(name, taken), child.Name);
				taken.Add(child.Name);
				children.Add(child);
			}
			else if (action == 3)
			{
				Instance child = children[random.Next(children.Count)];
				string name = names[random.Next(names.Length)];
				if (child.Name == name) continue;
				taken.Remove(child.Name);
				child.Name = name;
				Assert.Equal(ExpectedName(name, taken), child.Name);
				taken.Add(child.Name);
			}
			else
			{
				int index = random.Next(children.Count);
				taken.Remove(children[index].Name);
				children[index].DeleteNow();
				children.RemoveAt(index);
			}
		}
	}

	[Fact]
	public void Names_BecomeUniqueWhenATreeLeavesTemporary()
	{
		Folder root = World.New<Folder>();
		Folder inner = World.New<Folder>();
		inner.Parent = root;
		foreach (Folder parent in new[] { root, inner })
		{
			for (int i = 0; i < 3; i++)
			{
				Folder child = World.New<Folder>();
				child.Name = "Same";
				child.Parent = parent;
			}
		}

		root.Parent = World.Environment;

		string[] rootNames = [.. root.GetChildren().Select(c => c.Name)];
		string[] innerNames = [.. inner.GetChildren().Select(c => c.Name)];
		Assert.Equal(["Folder", "Same2", "Same3", "Same"], rootNames);
		Assert.Equal(["Same2", "Same3", "Same"], innerNames);

		root.Parent = World.Hidden;
		root.Parent = null;
		root.Parent = World.Environment;

		Assert.Equal(rootNames, root.GetChildren().Select(c => c.Name));
		Assert.Equal(innerNames, inner.GetChildren().Select(c => c.Name));
		foreach (Instance child in root.GetDescendants())
		{
			Assert.Same(child, child.Parent!.FindChild(child.Name));
		}
	}

	[Fact]
	public void New_KeepsTheNameGivenByAChildAddedHandler()
	{
		Folder parent = NewFolder("Parent");
		Assert.Equal("Folder", World.New<Folder>(parent).Name);
		Assert.Equal("Folder2", World.New<Folder>(parent).Name);

		parent.ChildAdded.Connect((Instance child) => child.Name = "Renamed");
		Assert.Equal("Renamed", World.New<Folder>(parent).Name);
	}

	[Fact]
	public void LegacyFindChild_ForgetsOldNames()
	{
		Folder parent = World.New<Folder>();
		Folder child = World.New<Folder>();
		child.Name = "A";
		child.Parent = parent;
		// Ready registers the child under its name
		parent.Parent = World.Environment;
		Assert.Same(child, parent.LegacyFindChild("A"));

		child.Name = "B";
		Assert.Null(parent.LegacyFindChild("A"));
		Assert.Same(child, parent.LegacyFindChild("B"));

		child.DeleteNow();
		Assert.Null(parent.LegacyFindChild("B"));

		Folder replacement = NewFolder("A", parent);
		Assert.Same(replacement, parent.LegacyFindChild("A"));

		replacement.LegacyName = "C";
		Assert.Null(parent.LegacyFindChild("A"));
		Assert.Same(replacement, parent.LegacyFindChild("C"));
	}

	// ---- Queries ----

	private static List<Instance> Descendants(Instance instance)
	{
		List<Instance> result = [];
		foreach (Instance child in instance.GetChildren())
		{
			result.Add(child);
			result.AddRange(Descendants(child));
		}
		return result;
	}

	[Fact]
	public void Queries_ReturnMatchesInTreeOrder()
	{
		Random random = new(11);
		Folder root = NewFolder("Root");
		List<Instance> all = [root];
		for (int i = 0; i < 200; i++)
		{
			Instance parent = all[random.Next(all.Count)];
			Instance child = random.Next(3) == 0 ? World.New<StringValue>(parent) : World.New<Folder>(parent);
			if (random.Next(4) == 0) child.AddTag("Tagged");
			all.Add(child);
		}

		List<Instance> expected = Descendants(root);
		Assert.True(root.GetDescendants().SequenceEqual(expected, ReferenceEqualityComparer.Instance));
		Assert.True(root.GetDescendantsWithTag("Tagged").SequenceEqual(expected.Where(i => i.HasTag("Tagged")), ReferenceEqualityComparer.Instance));

		foreach (Instance instance in all)
		{
			Instance[] children = instance.GetChildren();
			Assert.Same(children.FirstOrDefault(c => c is StringValue), instance.FindChildByClass("StringValue"));
			Assert.Same(children.FirstOrDefault(c => c is StringValue), instance.LegacyFindChildByClass("StringValue"));
			Assert.Same(children.FirstOrDefault(c => c.HasTag("Tagged")), instance.FindChildWithTag("Tagged"));
			Assert.True(instance.GetChildrenWithTag("Tagged").SequenceEqual(children.Where(c => c.HasTag("Tagged")), ReferenceEqualityComparer.Instance));
			Assert.True(instance.GetChildrenOfClass("Folder").SequenceEqual(children.Where(c => c is Folder), ReferenceEqualityComparer.Instance));
			Assert.True(instance.GetChildrenOfClass<Folder>().SequenceEqual(children.OfType<Folder>(), ReferenceEqualityComparer.Instance));
		}
	}

	[Fact]
	public void Equals_NeedsAnId()
	{
		PTImageAsset a = new(), b = new();
		Assert.False(a.Equals(b));
		Assert.True(a.Equals(a));

		a.ObjectID = b.ObjectID = "object";
		Assert.True(a.Equals(b));

		a.ExistInNetwork = b.ExistInNetwork = true;
		Assert.False(a.Equals(b));
		a.NetworkedObjectID = b.NetworkedObjectID = "network";
		Assert.True(a.Equals(b));

		Folder folder = NewFolder("Deleted");
		folder.DeleteNow();
		Assert.True(folder.Equals(folder));
	}

	// ---- Clone ----

	private InstanceValue NewReference(string name, Instance parent, Instance? value)
	{
		InstanceValue reference = World.New<InstanceValue>(parent);
		reference.Name = name;
		reference.Value = value;
		return reference;
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void Clone_PointsInnerReferencesAtTheClones(bool withParent)
	{
		Folder outside = NewFolder("Outside");
		Folder model = NewFolder("Model");
		Folder a = NewFolder("A", model);
		InstanceValue toSibling = NewReference("ToSibling", a, null);
		Folder b = NewFolder("B", model);
		toSibling.Value = b;
		NewReference("ToRoot", a, model);
		NewReference("ToParent", b, b);
		NewReference("ToOutside", b, outside);
		NewReference("ToNothing", b, null);
		InstanceValue toChild = NewReference("ToChild", b, null);
		toChild.Value = NewFolder("Inner", toChild);

		Instance clone = (Instance)model.Clone(withParent ? World.Environment : null);

		Instance cloneA = clone.FindChild("A")!, cloneB = clone.FindChild("B")!;
		Instance? Value(Instance parent, string name) => ((InstanceValue)parent.FindChild(name)!).Value;

		Assert.NotSame(b, cloneB);
		Assert.Same(cloneB, Value(cloneA, "ToSibling"));
		Assert.Same(clone, Value(cloneA, "ToRoot"));
		Assert.Same(cloneB, Value(cloneB, "ToParent"));
		Assert.Same(outside, Value(cloneB, "ToOutside"));
		Assert.Null(Value(cloneB, "ToNothing"));
		Assert.Same(cloneB.FindDescendant("ToChild.Inner"), Value(cloneB, "ToChild"));
		Assert.Same(b, toSibling.Value);
	}
}
