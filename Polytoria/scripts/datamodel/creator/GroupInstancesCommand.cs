// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Generic;
using System.Linq;
using static Polytoria.Datamodel.Creator.CreatorHistory;

namespace Polytoria.Datamodel.Creator;

internal sealed class GroupInstancesCommand(CreatorSelections selections, Instance[] instances, GroupAsEnum groupType) : IHistoryCommand
{
	private readonly List<(Instance Item, Instance Parent, int Index)> _origins = [];
	private Instance? _group;
	private Instance? _groupParent;
	private bool _applied;

	public string Title => "Group instances";

	public void Apply()
	{
		if (_group == null)
		{
			foreach (Instance instance in instances)
			{
				if (instance.Parent != null) _origins.Add((instance, instance.Parent, instance.Index));
			}

			_group = selections.GroupInstances(instances, groupType);
			_groupParent = _group.Parent;
			_origins.RemoveAll(origin => origin.Item.Parent != _group);
		}
		else
		{
			_group.ParentOverride = _groupParent;
			foreach (var (item, _, _) in _origins)
			{
				item.ParentOverride = _group;
			}
			selections.SelectOnly(_group);
		}
		_applied = true;
	}

	public void Revert()
	{
		if (_group == null) return;

		selections.DeselectAll();
		foreach (var (item, parent, index) in _origins.OrderBy(origin => origin.Index))
		{
			item.ParentOverride = parent;
			parent.MoveChild(item, index);
			selections.Select(item);
		}
		_group.ParentOverride = _group.Root.TemporaryContainer;
		_applied = false;
	}

	public void Dispose()
	{
		if (!_applied) _group?.Delete();
	}
}
