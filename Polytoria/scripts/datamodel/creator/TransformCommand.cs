// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;

namespace Polytoria.Datamodel.Creator;

internal sealed class TransformCommand(string title, (Dynamic Item, Transform3D Before, Transform3D After)[] changes) : IHistoryCommand
{
	public string Title => title;

	public void Apply()
	{
		foreach (var (item, _, after) in changes) Move(item, after);
	}

	public void Revert()
	{
		foreach (var (item, before, _) in changes) Move(item, before);
	}

	public void Dispose() { }

	private static void Move(Dynamic item, Transform3D to)
	{
		if (!item.IsDeleted) item.SetGlobalTransform(to);
	}
}
