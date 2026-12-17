// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Scripting;
using Polytoria.Shared;
using System;
using System.Collections.Generic;

namespace Polytoria.Datamodel.Creator;

internal sealed class CallbackCommand(string title) : IHistoryCommand
{
	public string Title { get; } = title;
	public List<PTCallback> DoCallbacks { get; } = [];
	public List<PTCallback> UndoCallbacks { get; } = [];

	public void Apply()
	{
		foreach (PTCallback callback in DoCallbacks)
		{
			Invoke(callback);
		}
	}

	public void Revert()
	{
		for (int index = UndoCallbacks.Count - 1; index >= 0; index--)
		{
			Invoke(UndoCallbacks[index]);
		}
	}

	public void Dispose() { }

	private static void Invoke(PTCallback callback)
	{
		try
		{
			callback?.Invoke();
		}
		catch (Exception ex)
		{
			PT.PrintErr(ex);
		}
	}
}
