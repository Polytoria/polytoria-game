// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;

namespace Polytoria.Datamodel;

[Instantiable]
public sealed partial class GradientSky : Sky
{
	private ShaderMaterial _mat = null!;

	[Editable, ScriptProperty]
	public Color SunDiscColor
	{
		get;
		set
		{
			field = value;
			_mat.SetShaderParameter("sun_disc_color", value);
			OnPropertyChanged();
		}
	} = new(1, 1, 1, 1);

	[Editable, ScriptProperty]
	public float SunDiscMultiplier
	{
		get;
		set
		{
			field = value;
			_mat.SetShaderParameter("sun_disc_multiplier", value);
			OnPropertyChanged();
		}
	} = 25;

	[Editable, ScriptProperty]
	public float SunDiscExponent
	{
		get;
		set
		{
			field = value;
			_mat.SetShaderParameter("sun_disc_exponent", value);
			OnPropertyChanged();
		}
	} = 125000;

	[Editable, ScriptProperty]
	public Color SunHaloColor
	{
		get;
		set
		{
			field = value;
			_mat.SetShaderParameter("sun_halo_color", value);
			OnPropertyChanged();
		}
	} = new(0.8970588f, 0.7760561f, 0.6661981f, 1);

	[Editable, ScriptProperty]
	public float SunHaloExponent
	{
		get;
		set
		{
			field = value;
			_mat.SetShaderParameter("sun_halo_exponent", value);
			OnPropertyChanged();
		}
	} = 125;

	[Editable, ScriptProperty]
	public float SunHaloContribution
	{
		get;
		set
		{
			field = value;
			_mat.SetShaderParameter("sun_halo_contribution", value);
			OnPropertyChanged();
		}
	} = 0.75f;

	[Editable, ScriptProperty]
	public Color HorizonLineColor
	{
		get;
		set
		{
			field = value;
			_mat.SetShaderParameter("horizon_line_color", value);
			OnPropertyChanged();
		}
	} = new(0.9044118f, 0.8872592f, 0.7913603f, 1);

	[Editable, ScriptProperty]
	public float HorizonLineExponent
	{
		get;
		set
		{
			field = value;
			_mat.SetShaderParameter("horizon_line_exponent", value);
			OnPropertyChanged();
		}
	} = 4;

	[Editable, ScriptProperty]
	public float HorizonLineContribution
	{
		get;
		set
		{
			field = value;
			_mat.SetShaderParameter("horizon_line_contribution", value);
			OnPropertyChanged();
		}
	} = 0.25f;

	[Editable, ScriptProperty]
	public Color SkyGradientTop
	{
		get;
		set
		{
			field = value;
			_mat.SetShaderParameter("sky_gradient_top", value);
			OnPropertyChanged();
		}
	} = new(0.172549f, 0.5686274f, 0.6941177f, 1);

	[Editable, ScriptProperty]
	public Color SkyGradientBottom
	{
		get;
		set
		{
			field = value;
			_mat.SetShaderParameter("sky_gradient_bottom", value);
			OnPropertyChanged();
		}
	} = new(0.764706f, 0.8156863f, 0.8509805f);

	[Editable, ScriptProperty]
	public float SkyGradientExponent
	{
		get;
		set
		{
			field = value;
			_mat.SetShaderParameter("sky_gradient_exponent", value);
			OnPropertyChanged();
		}
	} = 2.5f;

	public override void Init()
	{
		_mat = new()
		{
			Shader = GD.Load<Shader>("res://resources/shaders/skybox.gdshader")
		};
		SkyMaterial = _mat;

		base.Init();
	}
}
