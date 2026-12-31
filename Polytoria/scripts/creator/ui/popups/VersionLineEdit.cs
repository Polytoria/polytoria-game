// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using System;

namespace Polytoria.Creator.UI.Popups;

/// <summary>
/// LineEdit that always holds a major.minor.patch version
/// </summary>
public sealed partial class VersionLineEdit : LineEdit
{
	public override void _Ready()
	{
		Text = "1.0.0";

		// Block the edits that bypass key input
		SelectingEnabled = ContextMenuEnabled = MiddleMousePasteEnabled = DragAndDropSelectionEnabled = false;
	}

	public override void _GuiInput(InputEvent @event)
	{
		// Deferred so it runs after the click has placed the caret
		if (@event is InputEventMouseButton) Callable.From(SnapCaret).CallDeferred();

		if (@event is not InputEventKey { Pressed: true } key) return;
		if (key.Keycode is Key.Home or Key.End or Key.Tab or Key.Enter) return;
		AcceptEvent();

		if (key.Keycode is Key.Left or Key.Right)
		{
			MoveCaret(key.Keycode == Key.Left ? -1 : 1);
			return;
		}

		string text = Text;
		int caret = CaretColumn;
		char typed = (char)key.Unicode;

		if (key.Keycode is Key.Backspace or Key.Delete)
		{
			// Delete acts as a backspace on the digit after the caret
			if (key.Keycode == Key.Delete && (caret == text.Length || text[caret++] == '.')) return;
			if (caret == 0) return;

			int index = text[caret - 1] == '.' ? caret - 2 : caret - 1;
			(int start, int end) = GetSegment(text, index);
			bool lastDigit = end - start == 1;

			Text = lastDigit ? text.Remove(index, 1).Insert(index, "0") : text.Remove(index, 1);
			CaretColumn = lastDigit ? Math.Max(index - 1, 0) : index;
		}
		else if (char.IsAsciiDigit(typed))
		{
			(int start, int end) = GetSegment(text, caret);
			bool isZero = text[start..end] == "0";

			Text = isZero ? text.Remove(start, 1).Insert(start, typed.ToString()) : text.Insert(caret, typed.ToString());
			CaretColumn = isZero ? start + 1 : caret + 1;
		}
		else if (typed == '.')
		{
			int end = GetSegment(text, caret).End;
			if (end < text.Length) CaretColumn = GetSegment(text, end + 1).End;
		}
	}

	private bool IsAfterDot(int caret) => caret > 0 && Text[caret - 1] == '.';

	private void MoveCaret(int step)
	{
		int caret = Math.Clamp(CaretColumn + step, 0, Text.Length);
		CaretColumn = IsAfterDot(caret) ? caret + step : caret;
	}

	private void SnapCaret()
	{
		if (IsAfterDot(CaretColumn)) CaretColumn--;
	}

	private static (int Start, int End) GetSegment(string text, int position)
	{
		int start = position > 0 ? text.LastIndexOf('.', position - 1) + 1 : 0;
		int end = text.IndexOf('.', position);
		return (start, end < 0 ? text.Length : end);
	}
}
