// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Enums;

namespace Polytoria.Datamodel;

[Instantiable]
public partial class UIView : UIField
{
	private Color _borderColor;
	private Color _color;
	private BorderModeEnum _borderMode;
	private float _borderWidth;
	private float _cornerRadius;


	[Editable, ScriptProperty]
	public Color BorderColor
	{
		get => _borderColor;
		set
		{
			_borderColor = value;
			SetBorderColor(_borderColor);
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public Color Color
	{
		get => _color;
		set
		{
			_color = value;
			_styleBox.BgColor = _color;
			OnPropertyChanged();
		}
	}

	private void UpdateBorderOffset()
	{
		int rounded = Mathf.RoundToInt(_borderWidth);
		if (_borderMode == BorderModeEnum.Outline)
		{
			_styleBox.ExpandMarginBottom = rounded;
			_styleBox.ExpandMarginLeft = rounded;
			_styleBox.ExpandMarginRight = rounded;
			_styleBox.ExpandMarginTop = rounded;
		}
		else if (_borderMode == BorderModeEnum.Middle)
		{
			_styleBox.ExpandMarginBottom = rounded / 2;
			_styleBox.ExpandMarginLeft = rounded / 2;
			_styleBox.ExpandMarginRight = rounded / 2;
			_styleBox.ExpandMarginTop = rounded / 2;
		}
		else
		{
			_styleBox.ExpandMarginBottom = 0;
			_styleBox.ExpandMarginLeft = 0;
			_styleBox.ExpandMarginRight = 0;
			_styleBox.ExpandMarginTop = 0;
		}
	}

	[Editable, ScriptProperty]
	public BorderModeEnum BorderMode
	{
		get => _borderMode;
		set
		{
			_borderMode = value;
			UpdateBorderOffset();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public float BorderWidth
	{
		get => _borderWidth;
		set
		{
			_borderWidth = value;
			if (_borderWidth > 0 && BorderColor.A == 0)
				_borderWidth = 0;
			SetBorderWidth(Mathf.RoundToInt(_borderWidth));
			UpdateBorderOffset();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public float CornerRadius
	{
		get => _cornerRadius;
		set
		{
			_cornerRadius = value;
			SetCornerRadius(Mathf.RoundToInt(value));
			OnPropertyChanged();
		}
	}

	public override void Init()
	{
		base.Init();
		BorderColor = new(0, 0, 0);
		Color = new(1, 1, 1);
		BorderWidth = 0;
		CornerRadius = 0;
	}

}
