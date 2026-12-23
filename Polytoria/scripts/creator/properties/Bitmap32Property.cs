// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Datamodel.Data;
using Polytoria.Utils;
using System;
using System.Reflection.Metadata;

namespace Polytoria.Creator.Properties;

public sealed partial class Bitmap32Property : FoldableContainer, IProperty<uint>
{
	// Theme type for the buttons of set bits, one change is much cheaper than overriding each style of a button
	private static readonly StringName _onVariation = "BitOn";
	private static readonly StringName _offVariation = "";

	private uint _value;

	public event Action<object?>? ValueChanged;

	public uint Value
	{
		get => _value;
		set
		{
			_value = value;
			Refresh();
		}
	}

	private bool _resizing = false;

	public Type PropertyType { get; set; } = null!;

	public object? GetValue()
	{
		return Value;
	}

	public void SetValue(object? value)
	{
		if (value == null) return;
		Value = (uint)value;
	}

	private GridContainer _buttonGrid = null!;

	public void Refresh()
	{
		int i = 1;
		foreach (Node n in _buttonGrid.GetChildren())
		{
			if (n is Button btn)
			{
				btn.ThemeTypeVariation = BitmapUtils.Get(Value, i) ? _onVariation : _offVariation;
				i++;
			}
		}
	}

	public override void _Ready()
	{
		_buttonGrid = GetNode<GridContainer>("Buttons");
		Folded = true;
		Refresh();

		int i = 1;
		foreach (Node n in _buttonGrid.GetChildren())
		{
			if (n is Button btn)
			{
				int _i = i;
				btn.Pressed += () =>
				{
					Value = BitmapUtils.Set(Value, _i, !BitmapUtils.Get(Value, _i));
					ValueChanged?.Invoke(Value);
					Refresh();
				};

				i++;
			}
		}
	}
}
