// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Attributes;

namespace Polytoria.Datamodel;

[Instantiable]
public partial class BoolValue : ValueBase
{
	[Editable, ScriptProperty, DefaultValue(false)]
	public bool Value
	{
		get;
		set
		{
			bool oldVal = field;
			field = value;
			if (field != oldVal)
			{
				InvokeChanged();
			}

			OnPropertyChanged();
		}
	} = false;
}
