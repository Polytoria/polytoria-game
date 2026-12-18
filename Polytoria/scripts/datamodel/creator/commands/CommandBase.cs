// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;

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
		OnApply();
		Applied = true;
	}

	public void Revert()
	{
		OnRevert();
		Applied = false;
	}

	protected abstract void OnApply();
	protected abstract void OnRevert();

	public virtual void Dispose() { }
}
