// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Polytoria.Datamodel.Creator;

internal sealed class CreateInstancesCommand(CreatorSelections selections, Instance[] instances, Instance[] parents, string title) : CommandBase
{
	public override string Title => title;

	protected override void OnApply()
	{
		for (int index = 0; index < instances.Length; index++)
		{
			instances[index].ParentOverride = parents[index];
			selections.Select(instances[index]);
		}
	}

	protected override void OnRevert()
	{
		selections.DeselectAll();
		foreach (Instance instance in instances)
		{
			instance.ParentOverride = instance.Root.TemporaryContainer;
			selections.Deselect(instance);
		}
	}

	public override void Dispose()
	{
		if (Applied) return;

		foreach (Instance instance in instances)
		{
			instance.Delete();
		}
	}
}
