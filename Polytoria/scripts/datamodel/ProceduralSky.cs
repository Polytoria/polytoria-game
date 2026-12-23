// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;

namespace Polytoria.Datamodel;

[Instantiable]
public sealed partial class ProceduralSky : Sky
{
	private ProceduralSkyMaterial _mat = null!;

	private const float SunSizeConversion = 750;

	[Editable, ScriptProperty]
	public float SunSize
	{
		get;
		set
		{
			field = value;
			_mat.SunAngleMax = field * SunSizeConversion;
			OnPropertyChanged();
		}
	} = 0.04f;

	[Editable, ScriptProperty]
	public Color SkyTint
	{
		get;
		set
		{
			field = value;
			_mat.SkyTopColor = value;
			OnPropertyChanged();
		}
	} = new(168 / 255f, 168 / 255f, 168 / 255f, 1);

	[Editable, ScriptProperty]
	public Color HorizonColor
	{
		get;
		set
		{
			field = value;
			_mat.SkyHorizonColor = value;
			_mat.GroundBottomColor = value;
			OnPropertyChanged();
		}
	} = new(185 / 255f, 185 / 255f, 185 / 255f, 1);


	[Editable, ScriptProperty]
	public Color GroundColor
	{
		get;
		set
		{
			field = value;
			_mat.GroundBottomColor = value;
			OnPropertyChanged();
		}
	} = new(185 / 255f, 185 / 255f, 185 / 255f, 1);

	[Editable, ScriptProperty]
	public float Exposure
	{
		get;
		set
		{
			field = value;
			_mat.EnergyMultiplier = value;
			OnPropertyChanged();
		}
	} = 1.2f;

	public override void Init()
	{
		_mat = new();
		SkyMaterial = _mat;

		base.Init();
	}
}
