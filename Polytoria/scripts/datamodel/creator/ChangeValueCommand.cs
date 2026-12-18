// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;

namespace Polytoria.Datamodel.Creator;

internal sealed class ChangeValueCommand<TTarget, TValue>(
	string title, TTarget[] targets, TValue[] oldValues, TValue newValue,
	Action<TTarget, TValue> set, Action<TValue>? onChanged = null) : IHistoryCommand
	where TTarget : NetworkedObject
{
	public string Title => title;

	public void Apply()
	{
		foreach (TTarget target in targets) Set(target, newValue);
		onChanged?.Invoke(newValue);
	}

	public void Revert()
	{
		for (int index = 0; index < targets.Length; index++) Set(targets[index], oldValues[index]);
		if (oldValues.Length > 0) onChanged?.Invoke(oldValues[0]);
	}

	public void Dispose() { }

	private void Set(TTarget target, TValue value)
	{
		if (!target.IsDeleted) set(target, value);
	}
}
