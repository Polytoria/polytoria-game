// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using System;
using System.Text.RegularExpressions;

namespace Polytoria.Creator.Properties;

public sealed partial class StringProperty : LineEdit, IProperty<string>
{
	private string _value = "";
	private string _shownText = "";

	public string Value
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
		Value = (string)value;
	}

	public void Refresh()
	{
		Text = Value;
		_shownText = Text;
	}

	public override void _Ready()
	{
		Refresh();

		TextSubmitted += _ => Commit();

		FocusExited += () =>
		{
			if (Text != _shownText) Commit();
		};
	}

	private void Commit()
	{
		// The shown value is not escaped, only what the user typed can have escape sequences
		if (Text != _shownText) Value = Unescape(Text);
		ValueChanged?.Invoke(Value);
	}

	private static string Unescape(string text)
	{
		try
		{
			return Regex.Unescape(text);
		}
		catch (ArgumentException)
		{
			// Backslashes that are no escape sequence, for example in a Windows path
			return text;
		}
	}
}
