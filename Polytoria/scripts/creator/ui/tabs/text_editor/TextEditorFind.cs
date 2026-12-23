// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Creator.LSP;
using System;
using System.Collections.Generic;

namespace Polytoria.Creator.UI.TextEditor;

public sealed partial class TextEditorFind : Control
{
	[Export] private LineEdit _searchField = null!;
	[Export] private LineEdit _replaceField = null!;
	[Export] private Button _prevButton = null!;
	[Export] private Button _nextButton = null!;
	[Export] private Button _closeButton = null!;
	[Export] private Button _replaceButton = null!;
	[Export] private Button _replaceAllButton = null!;
	[Export] private Label _searchIndexLabel = null!;
	[Export] private BaseButton _caseSenstiveCheck = null!;
	[Export] private BaseButton _wholeWordCheck = null!;

	private readonly List<Vector2I> _searchResults = [];
	private int _currentResultIndex = -1;

	public TextEditorRoot Root = null!;

	public bool Active = false;

	public override void _Ready()
	{
		_closeButton.Pressed += Close;
		Visible = false;
		_searchField.TextChanged += OnSearchChanged;
		_searchField.TextSubmitted += (_) => FindNext();
		_replaceField.TextSubmitted += (_) => ReplaceCurrentMatch();
		_nextButton.Pressed += FindNext;
		_prevButton.Pressed += FindPrevious;
		_replaceButton.Pressed += ReplaceCurrentMatch;
		_replaceAllButton.Pressed += ReplaceAll;
		_caseSenstiveCheck.Pressed += SearchCurrent;
		_wholeWordCheck.Pressed += SearchCurrent;
		base._Ready();
	}

	public override void _Input(InputEvent @event)
	{
		if (@event is InputEventKey key && key.Pressed && key.Keycode == Key.Escape && Active)
			Close();
		base._Input(@event);
	}

	private void OnSearchFieldInput(InputEvent @event)
	{
		if (@event is InputEventKey key && key.Pressed)
		{
			if (key.Keycode == Key.Enter)
			{
				FindNext();
			}
		}
	}

	private void OnReplaceFieldInput(InputEvent @event)
	{
		if (@event is InputEventKey key && key.Pressed)
		{
			if (key.Keycode == Key.Enter)
			{
				ReplaceCurrentMatch();
			}
		}
	}

	private void OnSearchChanged(string newText)
	{
		OnSearch(newText);
	}

	private void SearchCurrent()
	{
		if (!Active) return;
		OnSearch(_searchField.Text);
	}

	public void OnSearch(string str)
	{
		FindAllMatches(str);

		if (string.IsNullOrEmpty(str))
		{
			_currentResultIndex = -1;
			_searchIndexLabel.Text = "";
			return;
		}

		JumpToResultFrom(Vector2I.Zero);
	}

	private void FindAllMatches(string searchText)
	{
		_searchResults.Clear();
		if (string.IsNullOrEmpty(searchText)) return;

		StringComparison comparison = _caseSenstiveCheck.ButtonPressed
			? StringComparison.Ordinal
			: StringComparison.OrdinalIgnoreCase;

		int lineCount = Root.CodeEditor.GetLineCount();

		for (int line = 0; line < lineCount; line++)
		{
			string lineText = Root.CodeEditor.GetLine(line);
			int index = 0;

			while (index < lineText.Length)
			{
				index = lineText.IndexOf(searchText, index, comparison);
				if (index == -1) break;

				// Check whole word
				if (_wholeWordCheck.ButtonPressed)
				{
					bool validStart = index == 0 || !IsWordChar(lineText[index - 1]);
					bool validEnd = index + searchText.Length >= lineText.Length ||
								   !IsWordChar(lineText[index + searchText.Length]);

					if (!validStart || !validEnd)
					{
						index++;
						continue;
					}
				}

				_searchResults.Add(new(line, index));
				index += searchText.Length;
			}
		}
	}

	private void FindNext()
	{
		// The script can be edited while the panel is open
		FindAllMatches(_searchField.Text);
		if (_searchResults.Count == 0) return;

		_currentResultIndex = (_currentResultIndex + 1) % _searchResults.Count;
		JumpToResult(_currentResultIndex);
		UpdateResultLabel();
	}

	private void FindPrevious()
	{
		FindAllMatches(_searchField.Text);
		if (_searchResults.Count == 0) return;

		_currentResultIndex--;
		if (_currentResultIndex < 0 || _currentResultIndex >= _searchResults.Count)
			_currentResultIndex = _searchResults.Count - 1;

		JumpToResult(_currentResultIndex);
		UpdateResultLabel();
	}

	private static bool IsWordChar(char c)
	{
		return char.IsLetterOrDigit(c) || c == '_';
	}

	/// <summary>
	/// Jump to the first result at or after a position, starts over at the end of the script
	/// </summary>
	private void JumpToResultFrom(Vector2I position)
	{
		_currentResultIndex = _searchResults.FindIndex(result => result >= position);
		if (_currentResultIndex == -1 && _searchResults.Count > 0) _currentResultIndex = 0;

		JumpToResult(_currentResultIndex);
		UpdateResultLabel();
	}

	private void JumpToResult(int index)
	{
		if (index < 0 || index >= _searchResults.Count) return;

		var result = _searchResults[index];
		int line = result.X;
		string lineText = Root.CodeEditor.GetLine(line);
		int column = LspHelper.ToEditorColumn(lineText, result.Y, LspHelper.Utf16);
		int endColumn = LspHelper.ToEditorColumn(lineText, result.Y + _searchField.Text.Length, LspHelper.Utf16);

		Root.CodeEditor.Select(line, column, line, endColumn);
		Root.CodeEditor.CenterViewportToCaret();
	}

	private void UpdateResultLabel()
	{
		if (_searchResults.Count == 0)
		{
			_searchIndexLabel.Text = "No results";
		}
		else
		{
			_searchIndexLabel.Text = $"{_currentResultIndex + 1} of {_searchResults.Count}";
		}
	}

	private void ReplaceCurrentMatch()
	{
		if (_currentResultIndex < 0 || _currentResultIndex >= _searchResults.Count) return;
		if (string.IsNullOrEmpty(_searchField.Text)) return;

		var result = _searchResults[_currentResultIndex];
		FindAllMatches(_searchField.Text);

		// Only replace what is selected, it can be gone after an edit
		if (_searchResults.Contains(result))
		{
			ReplaceMatch(result);
			result.Y += _replaceField.Text.Length;
			FindAllMatches(_searchField.Text);
		}

		JumpToResultFrom(result);
	}

	private void ReplaceAll()
	{
		if (string.IsNullOrEmpty(_searchField.Text)) return;
		FindAllMatches(_searchField.Text);

		// An empty complex operation would be merged with other edits in the undo history
		if (_searchResults.Count == 0)
		{
			UpdateResultLabel();
			return;
		}

		Root.CodeEditor.BeginComplexOperation();
		try
		{
			// Replace from bottom to top to maintain indices
			for (int i = _searchResults.Count - 1; i >= 0; i--)
			{
				ReplaceMatch(_searchResults[i]);
			}
		}
		finally
		{
			Root.CodeEditor.EndComplexOperation();
		}

		// Refresh search results
		SearchCurrent();
	}

	private void ReplaceMatch(Vector2I match)
	{
		string lineText = Root.CodeEditor.GetLine(match.X);
		string newLineText = lineText.Remove(match.Y, _searchField.Text.Length)
									 .Insert(match.Y, _replaceField.Text);
		Root.CodeEditor.SetLine(match.X, newLineText);
	}

	public void Open(string curText = "")
	{
		Active = true;
		Visible = true;
		_searchField.GrabFocus();

		if (!string.IsNullOrEmpty(curText))
		{
			_searchField.Text = curText;
		}
		SearchCurrent();
	}

	public void Close()
	{
		Active = false;
		Visible = false;
		Root.CodeEditor.GrabFocus();
	}
}
