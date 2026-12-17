// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Shared;

namespace Polytoria.Datamodel.Creator;

internal sealed class CreateInstancesCommand(CreatorSelections selections, Instance[] instances, Instance[] parents, string title) : IHistoryCommand
{
	private bool _applied;

	public string Title => title;

	public void Apply()
	{
		for (int index = 0; index < instances.Length; index++)
		{
			instances[index].ParentOverride = parents[index];
			instances[index].Name = instances[index].Name.TrimSuffix("_DELETED");
			selections.Select(instances[index]);
		}
		_applied = true;
	}

	public void Revert()
	{
		selections.DeselectAll();
		foreach (Instance instance in instances)
		{
			instance.ParentOverride = instance.Root.TemporaryContainer;
			instance.Name += "_DELETED";
			selections.Deselect(instance);
		}
		_applied = false;
	}

	public void Dispose()
	{
		if (_applied) return;

		foreach (Instance instance in instances)
		{
			instance.Delete();
		}
	}
}
