using System;
using System.IO;
using System.Text;

namespace Polytoria.Creator.LSP;

public static class LspHelper
{
	public const string Utf8 = "utf-8";
	public const string Utf16 = "utf-16";
	public const string Utf32 = "utf-32";

	public static string PathToUri(string path)
	{
		return new Uri(Path.GetFullPath(path)).AbsoluteUri;
	}

	/// <summary>
	/// Convert a column of the editor, which counts code points, to the units of an encoding
	/// </summary>
	public static int ToEncodedColumn(string line, int column, string encoding)
	{
		int encodedColumn = 0;
		foreach (Rune rune in line.EnumerateRunes())
		{
			if (column <= 0) break;
			column--;
			encodedColumn += GetLength(rune, encoding);
		}
		return encodedColumn;
	}

	/// <summary>
	/// Convert a column in units of an encoding to the column in the editor
	/// </summary>
	public static int ToEditorColumn(string line, int encodedColumn, string encoding)
	{
		int column = 0;
		foreach (Rune rune in line.EnumerateRunes())
		{
			encodedColumn -= GetLength(rune, encoding);
			if (encodedColumn < 0) break;
			column++;
		}
		return column;
	}

	private static int GetLength(Rune rune, string encoding) => encoding switch
	{
		Utf8 => rune.Utf8SequenceLength,
		Utf32 => 1,
		_ => rune.Utf16SequenceLength
	};
}
