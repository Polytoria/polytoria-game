// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Datamodel.Interfaces;
using System.Linq;

namespace Polytoria.Datamodel.Creator;

internal sealed class UngroupInstancesCommand : CommandBase
{
	private readonly record struct Entry(Instance Model, Instance Parent, int Index, Instance[] Children);

	private readonly CreatorSelections _selections;
	private readonly Entry[] _groups;

	public override string Title => "Ungroup instances";
	public bool IsEmpty => _groups.Length == 0;

	public UngroupInstancesCommand(CreatorSelections selections, Instance[] instances)
	{
		_selections = selections;
		_groups = [.. instances
			.Where(instance => instance is (IGroup or RigidBody) && instance.Parent != null)
			.Select(instance => new Entry(instance, instance.Parent!, instance.Index, instance.GetChildren()))];
	}

	protected override void OnApply()
	{
		_selections.DeselectAll();
		foreach (var (model, parent, _, children) in _groups)
		{
			foreach (Instance child in children)
			{
				child.ParentOverride = parent;
				_selections.Select(child);
			}
			model.ParentOverride = model.Root.TemporaryContainer;
		}
	}

	protected override void OnRevert()
	{
		_selections.DeselectAll();
		foreach (var (model, parent, index, children) in _groups.OrderBy(group => group.Index))
		{
			model.ParentOverride = parent;
			parent.MoveChild(model, index);
			foreach (Instance child in children)
			{
				child.ParentOverride = model;
			}
			_selections.Select(model);
		}
	}

	public override void Dispose()
	{
		if (!Applied) return;

		foreach (Entry group in _groups)
		{
			group.Model.Delete();
		}
	}
}
