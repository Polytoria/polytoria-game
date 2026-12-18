// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Linq;

namespace Polytoria.Datamodel.Creator;

internal sealed class DeleteInstancesCommand(CreatorSelections selections, Instance[] instances) : CommandBase
{
	private readonly record struct Entry(Instance Instance, Instance Parent, int Index);

	private readonly Entry[] _entries = [.. instances
		.Where(instance => instance.Parent != null)
		.Select(instance => new Entry(instance, instance.Parent!, instance.Index))];

	public override string Title => "Delete instances";

	protected override void OnApply()
	{
		foreach (Entry entry in _entries)
		{
			entry.Instance.ParentOverride = entry.Instance.Root.TemporaryContainer;
			selections.Deselect(entry.Instance);
		}
	}

	protected override void OnRevert()
	{
		selections.DeselectAll();
		foreach (Entry entry in _entries.OrderBy(entry => entry.Index))
		{
			entry.Instance.ParentOverride = entry.Parent;
			entry.Parent.MoveChild(entry.Instance, entry.Index);
			selections.Select(entry.Instance);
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
