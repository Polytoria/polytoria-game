// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Polytoria.Datamodel.Creator;

internal sealed class ReparentInstancesCommand(CreatorSelections selections, (Instance Item, Instance? OldParent, int OldIndex, Instance NewParent, int NewIndex)[] moves) : CommandBase
{
	public override string Title => $"Move {moves.Length} instance(s)";

	protected override void OnApply()
	{
		selections.DeselectAll();
		foreach (var (item, _, _, newParent, newIndex) in moves)
		{
			if (item.Parent != newParent) item.Parent = newParent;
			newParent.MoveChild(item, newIndex);
			selections.Select(item);
		}
	}

	protected override void OnRevert()
	{
		selections.DeselectAll();
		for (int index = moves.Length - 1; index >= 0; index--)
		{
			var (item, oldParent, oldIndex, _, _) = moves[index];
			if (oldParent == null) continue;

			item.ParentOverride = oldParent;
			oldParent.MoveChild(item, oldIndex);
			selections.Select(item);
		}
	}
}
