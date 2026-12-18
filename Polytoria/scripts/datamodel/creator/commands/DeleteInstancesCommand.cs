// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Linq;

namespace Polytoria.Datamodel.Creator;

internal sealed class DeleteInstancesCommand : CommandBase
{
	private readonly record struct Entry(Instance Instance, string OriginalName, Instance Parent, int Index);

	private readonly CreatorSelections _selections;
	private readonly Entry[] _entries;

	public override string Title => "Delete instances";

	public DeleteInstancesCommand(CreatorSelections selections, Instance[] instances)
	{
		_selections = selections;
		_entries = [.. instances
			.Where(instance => instance.Parent != null)
			.Select(instance => new Entry(instance, instance.Name, instance.Parent!, instance.Index))];
	}

	protected override void OnApply()
	{
		foreach (Entry entry in _entries)
		{
			entry.Instance.ParentOverride = entry.Instance.Root.TemporaryContainer;
			entry.Instance.Name = entry.OriginalName + "_DELETED";
			_selections.Deselect(entry.Instance);
		}
	}

	protected override void OnRevert()
	{
		_selections.DeselectAll();
		foreach (Entry entry in _entries.OrderBy(entry => entry.Index))
		{
			entry.Instance.ParentOverride = entry.Parent;
			entry.Instance.Name = entry.OriginalName;
			entry.Parent.MoveChild(entry.Instance, entry.Index);
			_selections.Select(entry.Instance);
		}
	}

	public override void Dispose()
	{
		if (!Applied) return;

		foreach (Entry entry in _entries)
		{
			entry.Instance.Delete();
		}
	}
}
