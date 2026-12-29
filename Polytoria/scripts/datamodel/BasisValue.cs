// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;

namespace Polytoria.Datamodel;

[Instantiable]
public partial class BasisValue : ValueBase
{
	[Editable, ScriptProperty]
	public Basis Value
	{
		get;
		set
		{
			Basis oldVal = field;
			field = value;
			if (field != oldVal)
			{
				InvokeChanged();
			}
			OnPropertyChanged();
		}
	} = Basis.Identity;
}
