// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using System;

namespace Polytoria.Creator.Properties;

public sealed partial class BasisProperty : VBoxContainer, IProperty<Basis>
{

	private Vector3Property _x = null!;
	private Vector3Property _y = null!;
	private Vector3Property _z = null!;

	private Basis _value;

	public Basis Value
	{
		get => _value;
		set
		{
			_value = value;
			Refresh();
		}
	}

	public Type PropertyType { get; set; } = null!;

	public event Action<object?>? ValueChanged;

	public object? GetValue()
	{
		return Value;
	}

	public void SetValue(object? value)
	{
		if (value == null) return;
		Value = (Basis)value;
	}

	public void Refresh()
	{
		Basis value = Value;
		_x.SetValue(value.X);
		_y.SetValue(value.Y);
		_z.SetValue(value.Z);
	}

	public override void _Ready()
	{
		_x = GetNode<Vector3Property>("X");
		_y = GetNode<Vector3Property>("Y");
		_z = GetNode<Vector3Property>("Z");

		ConnectAxis(_x, axisIndex: 0);
		ConnectAxis(_y, axisIndex: 1);
		ConnectAxis(_z, axisIndex: 2);

		Refresh();
	}

	private void ConnectAxis(Vector3Property spinBox, int axisIndex)
	{
		spinBox.ValueChanged += value =>
		{
			Basis current = Value;
			Basis newValue = axisIndex switch
			{
				0 => new Basis((Vector3)value, current.Y, current.Z),
				1 => new Basis(current.X, (Vector3)value, current.Z),
				2 => new Basis(current.X, current.Y, (Vector3)value),
				_ => current
			};

			ValueChanged?.Invoke(newValue);
		};
	}
}
