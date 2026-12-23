// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Generic;

namespace Polytoria.Datamodel.Creator;

/// <summary>
/// Moves the instances in the given order to where <paramref name="index"/> is among the children of the new parent.
/// </summary>
internal sealed class ReparentInstancesCommand(CreatorSelections selections, Instance[] instances, Instance newParent, int index) : CommandBase
{
	private readonly List<(Instance Item, Instance Parent, int Index)> _origins = [];

	public override string Title => $"Move {instances.Length} instance(s)";

	protected override void OnApply()
	{
		_origins.Clear();
		selections.DeselectAll();

		int insertAt = index;
		foreach (Instance item in instances)
		{
			Instance oldParent = item.Parent!;
			int oldIndex = oldParent.Children.IndexOf(item);
			_origins.Add((item, oldParent, oldIndex));

			if (oldParent != newParent) item.Parent = newParent;

			// An item from in front of the insertion point leaves a gap there, which makes room for it
			bool fillsOwnGap = oldParent == newParent && oldIndex < insertAt;
			newParent.MoveChild(item, fillsOwnGap ? insertAt - 1 : insertAt++);
			selections.Select(item);
		}
	}

	protected override void OnRevert()
	{
		selections.DeselectAll();
		for (int origin = _origins.Count - 1; origin >= 0; origin--)
		{
			var (item, oldParent, oldIndex) = _origins[origin];
			item.ParentOverride = oldParent;
			oldParent.MoveChild(item, oldIndex);
		}
		foreach (Instance item in instances) selections.Select(item);
	}
}
