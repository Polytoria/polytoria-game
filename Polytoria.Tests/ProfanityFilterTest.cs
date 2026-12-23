// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Utils;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Polytoria.Tests;

public class ProfanityFilterTest
{
	static ProfanityFilterTest()
	{
		// The reference uses more patterns than the default cache holds
		Regex.CacheSize = 256;
	}

	private static readonly string[] _entries =
	[
		"swear", "Darn\r", "\r", "naïve", "a.b",
		"heck*", "*gosh", "fi*le", "dot.*", "(*bad",
		"sh[i1]t+", "^start", "end$", "one|two", "col(ou?)r", "[unclosed", @"\bbound\b",
		"foul phrase", "foul phrases again", "foul play", "wild* phrase", "bad)*", "end*)", @"spaced\s+regex", @"(a|b) c",
	];

	private static readonly string[] _tokens =
	[
		"swear", "SWEAR", "swearing", "darn", "naïve", "NAÏVE", "a.b", "axb",
		"heck", "Hecking", "ohgosh", "gosh", "fiddle", "dotty", "bad",
		"shit", "SH1TTT", "start", "restart", "bend", "ends", "one", "twofold", "atwo", "color", "Colour", "bound", "unbound",
		"foul", "phrase", "phrases", "wild", "wildest", "spaced", "regex", "b", "c",
		"\u200B", "sw\u200Bear", "\uFEFFheck", "fine", "Gold:", "50", "", "", "\t", "\n", "\tswear\n", "foul\tphrase", "\u00A0",
	];

	[Fact]
	public void Filter_MasksTheSameWordsAsTheReference()
	{
		ProfanityMatcher matcher = new(_entries);
		Random random = new(1);

		for (int i = 0; i < 5000; i++)
		{
			StringBuilder builder = new();
			for (int n = random.Next(1, 9); n > 0; n--)
			{
				builder.Append(_tokens[random.Next(_tokens.Length)]).Append(' ', random.Next(0, 3));
			}
			string input = builder.ToString();

			string filtered = matcher.Filter(input);

			Assert.Equal(input.Length, filtered.Length);
			Assert.Equal(CollapseSpaces(FilterReference(_entries, input)), CollapseSpaces(filtered));
		}
	}

	[Fact]
	public void Filter_MatchesTheReferenceForRandomLists()
	{
		Random random = new(2);
		for (int i = 0; i < 2000; i++)
		{
			string[] entries = [.. Enumerable.Range(0, random.Next(1, 12)).Select(_ => RandomText(random, "aabbAc  **.)-|", 6))];
			ProfanityMatcher matcher = new(entries);

			for (int j = 0; j < 20; j++)
			{
				string input = RandomText(random, "aabbBc   -.)\t", 14);
				Assert.Equal(CollapseSpaces(FilterReference(entries, input)), CollapseSpaces(matcher.Filter(input)));
			}
		}
	}

	[Theory]
	[InlineData("    nested", "    nested")]
	[InlineData("Gold:    50 ", "Gold:    50 ")]
	[InlineData("a  swear  b", "a  *****  b")]
	[InlineData("   ", "   ")]
	[InlineData("a foul   phrase", "***************")]
	[InlineData("foul\nphrase", "***********")]
	public void Filter_KeepsLengthAndSpacing(string input, string expected)
	{
		Assert.Equal(expected, new ProfanityMatcher(_entries).Filter(input));
	}

	[Fact]
	public void Filter_ReturnsTheInputWhenNothingMatches()
	{
		string input = "nothing  to mask";
		Assert.Same(input, new ProfanityMatcher(_entries).Filter(input));
	}

	[Fact]
	public void Filter_StaysCorrectAfterManyDifferentWords()
	{
		ProfanityMatcher matcher = new(_entries);
		for (int i = 0; i < 10000; i++)
		{
			Assert.Equal($"score {i} *****", matcher.Filter($"score {i} swear"));
		}
	}

	[Fact]
	public async Task Load_RunsOneDownloadAtATime()
	{
		TaskCompletionSource<string> response = new();
		int downloads = 0;
		int loaded = 0;
		ProfanityListLoader loader = new(() => { downloads++; return response.Task; }, _ => Task.CompletedTask);
		loader.Loaded += () => loaded++;

		Task first = loader.Load();
		for (int i = 0; i < 200; i++)
		{
			Assert.True(loader.Load().IsCompletedSuccessfully);
		}
		Assert.Null(loader.Matcher);

		response.SetResult("swear");
		await first;

		Assert.Equal(1, downloads);
		Assert.Equal(1, loaded);
		Assert.Equal("*****", loader.Matcher?.Filter("swear"));
	}

	[Fact]
	public async Task Load_RetriesWithGrowingDelayUntilAListArrives()
	{
		List<float> waits = [];
		int downloads = 0;
		int loaded = 0;
		ProfanityListLoader loader = new(() => ++downloads switch
		{
			<= 5 => Task.FromException<string>(new InvalidOperationException("offline")),
			6 => Task.FromResult(""),
			_ => Task.FromResult("swear")
		}, sec => { waits.Add(sec); return Task.CompletedTask; });
		loader.Loaded += () => loaded++;

		await loader.Load();

		Assert.Equal([5, 10, 20, 40, 60, 60], waits);
		Assert.Equal(1, loaded);
		Assert.NotNull(loader.Matcher);
	}

	[Fact]
	public async Task Load_RetriesWhenADownloadNeverFinishes()
	{
		int downloads = 0;
		ProfanityListLoader loader = new(
			() => ++downloads == 1 ? new TaskCompletionSource<string>().Task : Task.FromResult("swear"),
			_ => Task.CompletedTask)
		{
			DownloadTimeout = TimeSpan.FromMilliseconds(10)
		};

		await loader.Load();

		Assert.Equal(2, downloads);
		Assert.NotNull(loader.Matcher);
	}

	[Fact]
	public async Task Load_KeepsTheListWhenARefreshFails()
	{
		int downloads = 0;
		ProfanityListLoader loader = new(
			() => ++downloads == 1 ? Task.FromResult("swear") : Task.FromException<string>(new InvalidOperationException("offline")),
			_ => throw new InvalidOperationException("A refresh is not retried"));

		await loader.Load();
		await loader.Load();

		Assert.Equal(2, downloads);
		Assert.Equal("*****", loader.Matcher?.Filter("swear"));
	}

	[Fact]
	public async Task Load_FailingHandlerIsNotAFailedDownload()
	{
		int downloads = 0;
		ProfanityListLoader loader = new(() => { downloads++; return Task.FromResult("swear"); }, _ => Task.CompletedTask);
		loader.Loaded += () => throw new InvalidOperationException("label is gone");

		await loader.Load();

		Assert.Equal(1, downloads);
		Assert.NotNull(loader.Matcher);
	}

	private static string RandomText(Random random, string letters, int maxLength)
	{
		return new string(random.GetItems<char>(letters, random.Next(1, maxLength + 1)));
	}

	private static string CollapseSpaces(string text)
	{
		return string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries));
	}

	/// <summary>
	/// Straightforward version that tests every entry against every word, and joins the words with single spaces
	/// </summary>
	private static string FilterReference(string[] entries, string input)
	{
		string text = Regex.Replace(Regex.Replace(input, @"[\u200B\uFEFF]", ""), @"\s+", " ").Trim();
		foreach (string rawEntry in entries)
		{
			string entry = rawEntry.Trim();
			if (!entry.Contains(' ') && !entry.Contains(@"\s")) continue;

			string pattern = IsRegex(entry) ? entry
				: entry.Contains('*') ? ExpandWildcards(entry).Replace(" ", @"\s+")
				: @"\b" + Regex.Escape(entry).Replace(@"\ ", @"\s+") + @"\b";
			if (Matches(text, pattern)) return new string('*', input.Length);
		}

		List<string> words = [];
		foreach (string word in input.Split(' ', StringSplitOptions.RemoveEmptyEntries))
		{
			string matchWord = Regex.Replace(word.Trim(), @"[\u200B\uFEFF]", "");
			bool profane = Array.Exists(entries, rawEntry =>
			{
				string entry = rawEntry.Trim();
				if (IsRegex(entry)) return Matches(matchWord, "^" + entry);
				if (entry.Contains('*')) return Matches(matchWord, "^" + ExpandWildcards(entry));
				return matchWord.Equals(entry, StringComparison.OrdinalIgnoreCase);
			});
			words.Add(profane ? new string('*', word.Length) : word);
		}
		return string.Join(' ', words);
	}

	private static bool IsRegex(string entry) => Regex.IsMatch(entry, @"[\\(\[\^$|+?{]");

	private static string ExpandWildcards(string entry) => Regex.Replace(entry, @"(?<!\.)\*", ".*");

	private static bool Matches(string text, string pattern)
	{
		try
		{
			return Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase);
		}
		catch (ArgumentException)
		{
			return false;
		}
	}
}
