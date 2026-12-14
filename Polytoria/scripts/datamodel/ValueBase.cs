// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Attributes;
using Polytoria.Scripting;

namespace Polytoria.Datamodel;

[Abstract]
public partial class ValueBase : Instance
{
	private PTSignal? _changed;

	[ScriptProperty, IgnoreCleanup]
	public PTSignal Changed { get => _changed ??= new(); private set => _changed = value; }

	internal override void DisconnectSignals()
	{
		base.DisconnectSignals();
		_changed?.DisconnectAll();
	}

	protected void InvokeChanged()
	{
		_changed?.Invoke();
	}
}
