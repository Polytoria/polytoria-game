// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Attributes;
using Polytoria.Datamodel.Data;

namespace Polytoria.Datamodel;

[Instantiable]
public partial class RangeValue : ValueBase
{
	[Editable, ScriptProperty]
	public NumberRange Value
	{
		get;
		set
		{
			NumberRange oldVal = field;
			field = value;
			if (field.Min != oldVal.Min || field.Max != oldVal.Max)
			{
				InvokeChanged();
			}

			OnPropertyChanged();
		}
	} = new();
}
