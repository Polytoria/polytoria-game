// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using System;

namespace Polytoria.Utils;

public static class TextUtils
{
	private const int MaxTextSize = 512;

	/// <summary>
	/// Joins the words of a text with single spaces, other whitespace stays
	/// </summary>
	public static string CollapseSpaces(string text)
	{
		return string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries));
	}

	/// <param name="guess">Size the result is likely close to, 0 if unknown</param>
	public static int BoundsToTextSize(Font font, string text, Vector2 bounds, bool isWrapped, int guess = 0)
	{
		return FindLargestSize(Fits, guess);

		bool Fits(int size)
		{
			Vector2 textBounds;
			if (isWrapped)
			{
				textBounds = font.GetMultilineStringSize(
					text: text,
					alignment: HorizontalAlignment.Center,
					width: bounds.X,
					fontSize: size
				);
			}
			else textBounds = font.GetStringSize(text, HorizontalAlignment.Center, -1, size);

			return textBounds.X <= bounds.X && textBounds.Y <= bounds.Y;
		}
	}

	/// <summary>
	/// Returns the largest text size that fits, or 0 if none does
	/// </summary>
	public static int FindLargestSize(Func<int, bool> fits, int guess = 0)
	{
		int fitting = 0, tooLarge = MaxTextSize + 1;

		// Move away from the guess in growing steps until the result is enclosed
		if (guess > 0 && fits(guess))
		{
			fitting = guess;
			for (int step = 1; fitting + step < tooLarge; step *= 2)
			{
				if (fits(fitting + step)) fitting += step;
				else tooLarge = fitting + step;
			}
		}
		else if (guess > 0)
		{
			tooLarge = guess;
			for (int step = 1; tooLarge - step > fitting; step *= 2)
			{
				if (fits(tooLarge - step)) fitting = tooLarge - step;
				else tooLarge -= step;
			}
		}

		while (tooLarge - fitting > 1)
		{
			int size = (fitting + tooLarge) / 2;
			if (fits(size)) fitting = size;
			else tooLarge = size;
		}

		return fitting;
	}
}

/// <summary>
/// Fits a changing text into its bounds and measures only what the last result does not already answer
/// </summary>
internal sealed class TextSizeFitter
{
	private Font? _font;
	private string _text = "";
	private Vector2 _bounds;
	private bool _isWrapped;
	private int _size;

	public int Fit(Font font, string text, Vector2 bounds, bool isWrapped)
	{
		if (_font == font && _text == text && _bounds == bounds && _isWrapped == isWrapped) return _size;

		// More than one wrapped size can border on a size that is too large, a guess would make the result depend on earlier texts
		_size = TextUtils.BoundsToTextSize(font, text, bounds, isWrapped, isWrapped ? 0 : _size);
		_font = font;
		_text = text;
		_bounds = bounds;
		_isWrapped = isWrapped;
		return _size;
	}

	/// <summary>
	/// Measures again even if nothing seems to have changed
	/// </summary>
	public void Reset()
	{
		_font = null;
	}
}
