// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Linq;

namespace Polytoria.Creator.UI;

/// <summary>
/// Text of the search popup split into its filters and the text to look for
/// </summary>
internal sealed class SearchQuery
{
	private readonly string _text;
	private readonly string _classFilter = ""; // class:<class> e.g. class:InteractionPrompt
	private readonly string _typeFilter = ""; // type:Instance or type:File
	private readonly SearchType _searchType;

	private enum SearchType
	{
		All,
		Primary,
		Location,
		Content,
	}

	public SearchQuery(string input)
	{
		_searchType = input.FirstOrDefault() switch
		{
			'$' => SearchType.Primary,
			'!' => SearchType.Location,
			'%' => SearchType.Content,
			_ => SearchType.All
		};
		if (_searchType != SearchType.All) input = input[1..];

		_text = "";
		foreach (string part in input.Split(' '))
		{
			string[] filter = part.Split(':');
			if (filter.Length > 1 && filter[0].Equals("class", StringComparison.OrdinalIgnoreCase))
			{
				_classFilter = filter[1];
			}
			else if (filter.Length > 1 && filter[0].Equals("type", StringComparison.OrdinalIgnoreCase))
			{
				_typeFilter = filter[1];
			}
			else
			{
				_text = _text.Length == 0 ? part : _text + " " + part;
			}
		}
	}

	/// <returns>Matching candidates, the ones that match in most places come first</returns>
	public List<Search.SearchResult> Run(IEnumerable<Search.SearchResult> candidates)
	{
		return [.. candidates
			.Where(IsIncluded)
			.Select(result => (Result: result, Matches: CountMatches(result)))
			.Where(match => match.Matches > 0)
			.OrderByDescending(match => match.Matches)
			.Select(match => match.Result)];
	}

	private bool IsIncluded(Search.SearchResult result)
	{
		// Only instances have a class
		if (_classFilter != "")
			return result is Search.InstanceSearchResult instance && instance.Type.Equals(_classFilter, StringComparison.OrdinalIgnoreCase);

		return _typeFilter.ToLowerInvariant() switch
		{
			"" => true,
			"file" => result is Search.FileSearchResult,
			"instance" => result is Search.InstanceSearchResult,
			_ => false
		};
	}

	private int CountMatches(Search.SearchResult result)
	{
		int matches = 0;
		if (IsMatch(SearchType.Primary, result.Primary)) matches++;
		if (IsMatch(SearchType.Location, result.Location)) matches++;
		if (IsMatch(SearchType.Content, (result as Search.FileSearchResult)?.Content)) matches++;
		return matches;
	}

	private bool IsMatch(SearchType type, string? value)
	{
		return (_searchType == SearchType.All || _searchType == type) && value != null && value.Contains(_text, StringComparison.OrdinalIgnoreCase);
	}
}
