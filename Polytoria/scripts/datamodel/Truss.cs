// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Attributes;

namespace Polytoria.Datamodel;

[Instantiable]
public sealed partial class Truss : Part
{
	public override void InitOverrides()
	{
		base.InitOverrides();
		Shape = ShapeEnum.Truss;
	}

	[Editable, ScriptProperty, DefaultValue(1f)]
	public float ClimbSpeed
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue(true)]
	public bool Climbable
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	}
}
