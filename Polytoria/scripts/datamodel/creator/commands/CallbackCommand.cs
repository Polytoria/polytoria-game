// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Scripting;
using System.Collections.Generic;

namespace Polytoria.Datamodel.Creator;

internal sealed class CallbackCommand(string title) : CommandBase
{
	public override string Title => title;
	public List<PTCallback> DoCallbacks { get; } = [];
	public List<PTCallback> UndoCallbacks { get; } = [];

	protected override void OnApply()
	{
		foreach (PTCallback callback in DoCallbacks) callback.Invoke();
	}

	protected override void OnRevert()
	{
		for (int index = UndoCallbacks.Count - 1; index >= 0; index--) UndoCallbacks[index].Invoke();
	}
}
