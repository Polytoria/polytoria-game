// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Polytoria.Utils;

/// <summary>
/// Masks the entries of one profanity list in a text. Safe to use from any thread.
/// </summary>
/// <remarks>
/// An entry is a plain word or phrase, a wildcard pattern ("bad*") or a regular expression.
/// Entries with whitespace are searched in the whole text, and one hit masks all of it.
/// </remarks>
public sealed partial class ProfanityMatcher
{
	private const int MaxCachedWords = 4096;
	private const int MaxCachedWordLength = 64;

	private readonly List<Regex> _phrasePatterns = [];
	private readonly List<Regex> _wordPatterns = [];
	private readonly HashSet<string> _words = new(StringComparer.OrdinalIgnoreCase);
	private readonly ConcurrentDictionary<string, bool> _wordVerdicts = [];

	[GeneratedRegex(@"(?<!\.)\*")]
	private static partial Regex WildcardRegex();

	[GeneratedRegex(@"\s+")]
	private static partial Regex WhitespaceRegex();

	public ProfanityMatcher(IEnumerable<string> entries)
	{
		List<string> phrases = [];
		List<string> wildcards = [];

		foreach (string rawEntry in entries)
		{
			string entry = rawEntry.Trim();
			bool isPhrase = entry.Contains(' ') || entry.Contains(@"\s");

			if (entry.AsSpan().ContainsAny(@"\([^$|+?{"))
			{
				if (isPhrase) AddPattern(_phrasePatterns, entry);
				AddPattern(_wordPatterns, "^" + entry);
			}
			else if (entry.Contains('*'))
			{
				string pattern = WildcardRegex().Replace(entry, ".*");
				if (isPhrase) AddPattern(_phrasePatterns, pattern.Replace(" ", @"\s+"));
				if (TryParse(pattern) != null) wildcards.Add(pattern);
			}
			else
			{
				if (isPhrase) phrases.Add(Regex.Escape(entry).Replace(@"\ ", @"\s+"));
				_words.Add(entry);
			}
		}

		if (phrases.Count > 0) AddPattern(_phrasePatterns, $@"\b{AnyOf(phrases)}\b");
		if (wildcards.Count > 0) AddPattern(_wordPatterns, $"^{AnyOf(wildcards)}");
	}

	/// <summary>
	/// Replaces every matching word with asterisks. The result is as long as the input and keeps its spacing.
	/// </summary>
	public string Filter(string input)
	{
		string text = WhitespaceRegex().Replace(RemoveZeroWidth(input), " ").Trim();
		if (MatchesAny(_phrasePatterns, text)) return new string('*', input.Length);

		char[]? masked = null;
		int start = 0;
		while (start < input.Length)
		{
			int end = input.IndexOf(' ', start);
			if (end < 0) end = input.Length;

			if (end > start && IsProfane(input[start..end]))
			{
				masked ??= input.ToCharArray();
				masked.AsSpan(start, end - start).Fill('*');
			}
			start = end + 1;
		}
		return masked == null ? input : new string(masked);
	}

	private bool IsProfane(string word)
	{
		if (_wordVerdicts.TryGetValue(word, out bool profane)) return profane;

		string text = RemoveZeroWidth(word.Trim());
		profane = _words.Contains(text) || MatchesAny(_wordPatterns, text);

		if (word.Length <= MaxCachedWordLength)
		{
			if (_wordVerdicts.Count >= MaxCachedWords) _wordVerdicts.Clear();
			_wordVerdicts[word] = profane;
		}
		return profane;
	}

	/// <summary>
	/// Combines patterns without groups or references. Sorted, the regex engine tests a shared beginning only once.
	/// </summary>
	private static string AnyOf(List<string> patterns)
	{
		patterns.Sort(StringComparer.OrdinalIgnoreCase);
		return $"(?:{string.Join('|', patterns)})";
	}

	private static void AddPattern(List<Regex> patterns, string pattern)
	{
		if (TryParse(pattern) is Regex regex) patterns.Add(regex);
	}

	private static Regex? TryParse(string pattern)
	{
		try
		{
			return new Regex(pattern, RegexOptions.IgnoreCase);
		}
		catch (ArgumentException)
		{
			// The list is not validated, an invalid entry matches nothing
			return null;
		}
	}

	private static bool MatchesAny(List<Regex> patterns, string text)
	{
		foreach (Regex pattern in patterns)
		{
			if (pattern.IsMatch(text)) return true;
		}
		return false;
	}

	private static string RemoveZeroWidth(string text)
	{
		return text.Replace("\u200B", "").Replace("\uFEFF", "");
	}
}
