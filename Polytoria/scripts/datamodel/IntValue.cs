// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Attributes;

namespace Polytoria.Datamodel;

[Instantiable]
public partial class IntValue : ValueBase
{
	[Editable, ScriptProperty, DefaultValue(0)]
	public int Value
	{
		get;
		set
		{
			int oldVal = field;
			field = value;
			if (field != oldVal)
			{
				InvokeChanged();
			}

			OnPropertyChanged();
		}
	} = 0;
}
