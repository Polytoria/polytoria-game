// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Shared;
using System;

namespace Polytoria.Datamodel.Creator;

internal sealed class ChangeValueCommand<TTarget, TValue>(string title, TTarget[] targets, TValue[] oldValues, TValue newValue, Action<TTarget, TValue> set, Action<TValue>? onChanged = null) : CommandBase where TTarget : NetworkedObject
{
	public override string Title => title;

	protected override void OnApply()
	{
		foreach (TTarget target in targets) Set(target, newValue);
		Notify(newValue);
	}

	protected override void OnRevert()
	{
		for (int index = 0; index < targets.Length; index++) Set(targets[index], oldValues[index]);
		if (oldValues.Length > 0) Notify(oldValues[0]);
	}

	private void Set(TTarget target, TValue value)
	{
		if (!target.IsDeleted) set(target, value);
	}

	private void Notify(TValue value)
	{
		// The values are written at this point, a view that fails to show them must not undo that
		try
		{
			onChanged?.Invoke(value);
		}
		catch (Exception ex)
		{
			PT.PrintErr(ex);
		}
	}
}
