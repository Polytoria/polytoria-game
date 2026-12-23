// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Datamodel;
using Polytoria.Scripting;
using Polytoria.Shared;
using Polytoria.Utils;
using Polytoria.Utils.DTOs;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Polytoria.Tests;

public class PropsTest : WorldTest
{
	private static readonly PropertyInfo[] _partSignals = [.. typeof(Part).GetProperties().Where(p => p.PropertyType.IsAssignableTo(typeof(PTSignal)))];

	[Fact]
	public void ServiceAccessors_ReturnTheChildren()
	{
		foreach (Instance child in World.GetChildren())
		{
			Assert.Same(child, World.FindChild<Instance>(child.Name));
		}

		PropertyInfo[] accessors = [.. typeof(World).GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
			.Where(p => p.PropertyType.IsSubclassOf(typeof(Instance)))];
		Assert.Contains(accessors, p => p.Name == nameof(World.Environment));

		foreach (PropertyInfo accessor in accessors)
		{
			string name = accessor.Name == nameof(World.TemporaryContainer) ? "Temporary" : accessor.Name;
			Assert.Same(World.FindChild(name), accessor.GetValue(World));
		}
	}

	[Fact]
	public void ServiceAccessors_FollowMoveAndReplacement()
	{
		Hidden original = World.Hidden;
		original.NetworkParent = World.Lighting;
		Assert.Null(World.Hidden);

		Hidden replacement = Globals.LoadInstance<Hidden>(World);
		replacement.NetworkParent = World;
		Assert.Same(replacement, World.Hidden);

		replacement.NetworkParent = null;
		original.NetworkParent = World;
		Assert.Same(original, World.Hidden);
	}

	[Fact]
	public void ServiceAccessors_ReturnNullOnceRemoved()
	{
		Hidden hidden = World.Hidden;
		Hidden? duringRemoval = hidden;
		World.ChildRemoved.Connect(() => { duringRemoval = World.Hidden; });

		typeof(NetworkedObject).GetMethod("ForceDelete", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(hidden, null);

		Assert.True(hidden.IsDeleted);
		Assert.Null(duringRemoval);
		Assert.Null(World.Hidden);
	}

	[Fact]
	public void TypedFindChild_FollowsRenameAndDelete()
	{
		Folder folder = World.New<Folder>(World.Environment);
		Folder first = World.New<Folder>(folder);
		first.Name = "Target";
		Folder second = World.New<Folder>(folder);
		second.Name = "Other";
		Assert.Same(first, folder.FindChild<Folder>("Target"));

		first.Name = "Renamed";
		Assert.Null(folder.FindChild<Folder>("Target"));
		second.Name = "Target";
		Assert.Same(second, folder.FindChild<Folder>("Target"));

		second.Delete();
		Assert.Null(folder.FindChild<Folder>("Target"));
		Assert.Null(first.FindChild<Folder>("Target"));
		Assert.Throws<InvalidCastException>(() => folder.FindChild<StringValue>("Renamed"));

		folder.Delete();
		Assert.Null(folder.FindChild<Folder>("Renamed"));
	}

	[Fact]
	public void Signals_KeepTheirIdentity()
	{
		Part part = World.New<Part>(World.Environment);

		foreach (PropertyInfo property in _partSignals)
		{
			object? signal = property.GetValue(part);
			Assert.NotNull(signal);
			Assert.Same(signal, property.GetValue(part));
		}
	}

	[Fact]
	public void Signals_FireOnceConnected()
	{
		List<string> events = [];
		Folder parent = World.New<Folder>(World.Environment);
		Folder child = World.New<Folder>(World.Environment);
		parent.ChildAdded.Connect(() => events.Add("ChildAdded"));
		parent.ChildRemoved.Connect(() => events.Add("ChildRemoved"));
		child.TreeEntered.Connect(() => events.Add("TreeEntered"));
		child.TreeExited.Connect(() => events.Add("TreeExited"));
		child.Renamed.Connect(() => events.Add("Renamed"));
		child.TagAdded.Connect(() => events.Add("TagAdded"));
		child.TagRemoved.Connect(() => events.Add("TagRemoved"));
		child.Destroying.Connect(() => events.Add("Destroying"));

		child.Parent = parent;
		child.Name = "NewName";
		child.AddTag("Tag");
		child.RemoveTag("Tag");
		child.Parent = World.Environment;
		child.Delete();

		Assert.Equal(["TreeExited", "TreeEntered", "ChildAdded", "Renamed", "TagAdded", "TagRemoved", "TreeExited", "ChildRemoved", "TreeEntered", "Destroying"], events);
	}

	[Fact]
	public void Signals_AreDisconnectedOnDelete()
	{
		int calls = 0;
		Part part = World.New<Part>(World.Environment);
		PTSignal[] signals = [.. _partSignals.Select(p => (PTSignal)p.GetValue(part)!)];
		foreach (PTSignal signal in signals) signal.Connect(() => calls++);

		part.Delete();
		calls = 0;
		foreach (PTSignal signal in signals) signal.Invoke([null]);

		Assert.Equal(0, calls);
	}

	[Fact]
	public void Object_EqualsItself()
	{
		Folder folder = World.New<Folder>(World.Environment);
		Assert.True(folder.Equals(folder));
		folder.Delete();
		Assert.True(folder.Equals(folder));
	}

	[Fact]
	public void Clone_CopiesEditableProperties()
	{
		ColorValue original = World.New<ColorValue>(World.Environment);
		original.Value = new Color(0.5f, 0.25f, 1, 0.75f);
		original.Archivable = false;
		original.Tags = ["A", "B"];

		ColorValue clone = (ColorValue)original.Clone();

		Assert.NotSame(original, clone);
		Assert.Equal(original.Value, clone.Value);
		Assert.False(clone.Archivable);
		Assert.Equal(original.Tags, clone.Tags);
	}

	[Fact]
	public void ReplicateData_ContainsSerializedProperties()
	{
		StringValue text = World.New<StringValue>(World.Environment);
		text.Value = "Some text";
		text.Tags = ["A", "B"];
		ColorValue color = World.New<ColorValue>(World.Environment);
		color.Value = new Color(0.5f, 0.25f, 1, 0.75f);

		List<byte[]> textProps = [.. text.GetNetPropReplicateData().Select(p => p.ValueRaw)];
		Assert.Contains(SerializeUtils.Serialize("Some text"), textProps);
		Assert.Contains(SerializeUtils.Serialize<string[]>(["A", "B"]), textProps);
		Assert.Contains(SerializeUtils.Serialize(new ColorDto(color.Value)), color.GetNetPropReplicateData().Select(p => p.ValueRaw));

		int count = textProps.Count;
		text.Value = null!;
		Assert.Equal(count - 1, text.GetNetPropReplicateData().Length);
	}

	[Fact]
	public void DefaultValues_FitTheirProperties()
	{
		foreach (Type type in typeof(NetworkedObject).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(NetworkedObject))))
		{
			PropertyInfo[] editable = [.. type.GetProperties().Where(p => p.IsDefined(typeof(EditableAttribute), true))];
			Assert.Distinct(editable.Select(p => p.Name));

			foreach (PropertyInfo property in editable)
			{
				DefaultValueAttribute? attribute = property.GetCustomAttribute<DefaultValueAttribute>();
				if (attribute == null) continue;

				// The generated setter casts the value, which fails for null and a value type
				Assert.False(attribute.DefaultValue == null && property.PropertyType.IsValueType, $"{type.Name}.{property.Name}");
			}
		}
	}
}
