// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;

namespace Polytoria.Datamodel;

[Instantiable]
public partial class Vector2Value : ValueBase
{
	[Editable, ScriptProperty]
	public Vector2 Value
	{
		get;
		set
		{
			Vector2 oldVal = field;
			field = value;
			if (field != oldVal)
			{
				InvokeChanged();
			}

			OnPropertyChanged();
		}
	} = new(0, 0);
}
