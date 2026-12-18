// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using Polytoria.Shared;

namespace Polytoria.Datamodel.Creator;

internal abstract class CommandBase : IDisposable
{
	public abstract string Title { get; }

	/// <summary>
	/// True while the command's changes are in effect.
	/// </summary>
	protected bool Applied { get; private set; }

	public void Apply()
	{
		try
		{
			OnApply();
		}
		catch
		{
			WalkBack(OnRevert);
			throw;
		}
		Applied = true;
	}

	public void Revert()
	{
		try
		{
			OnRevert();
		}
		catch
		{
			WalkBack(OnApply);
			throw;
		}
		Applied = false;
	}

	protected abstract void OnApply();
	protected abstract void OnRevert();

	public virtual void Dispose() { }

	private static void WalkBack(Action inverse)
	{
		try
		{
			inverse();
		}
		catch (Exception ex)
		{
			PT.PrintErr("Couldn't fully walk back a failed history command: ", ex);
		}
	}
}
