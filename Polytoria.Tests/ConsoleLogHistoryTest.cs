// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Client.UI;
using System;
using System.Collections.Generic;
using System.Linq;
using static Polytoria.Scripting.LogDispatcher;

namespace Polytoria.Tests;

public class ConsoleLogHistoryTest
{
	private readonly ConsoleLogHistory _history = new();

	// What the console shows, updated the same way as the text label
	private readonly List<string> _shown = [];

	private static LogData Log(int id, int second)
	{
		return new() { ID = id.ToString(), Content = id.ToString(), LoggedAt = new DateTime(2026, 1, 1).AddSeconds(second) };
	}

	private bool Show()
	{
		ReadOnlySpan<LogData> logs = _history.TakePending(out bool replacesText);
		if (replacesText) _shown.Clear();
		foreach (LogData log in logs) _shown.Add(log.Content);
		return replacesText;
	}

	[Fact]
	public void Test_LogsAddedBetweenShowsAppearOnce()
	{
		_history.Add(Log(1, 1));
		_history.Add(Log(2, 2));
		Show();
		_history.Add(Log(3, 3));
		_history.Add(Log(4, 4));

		Assert.False(Show());
		Assert.Equal(["1", "2", "3", "4"], _shown);
		Assert.False(_history.HasPending);
	}

	[Fact]
	public void Test_DuplicateIDIsIgnored()
	{
		_history.Add(Log(1, 1));
		Show();
		_history.Add(Log(1, 5));

		Assert.False(_history.HasPending);
		Assert.Equal(1, _history.Count);
	}

	[Fact]
	public void Test_OlderLogReplacesText()
	{
		_history.Add(Log(1, 1));
		_history.Add(Log(3, 3));
		Show();
		_history.Add(Log(2, 2));

		Assert.True(Show());
		Assert.Equal(["1", "2", "3"], _shown);
	}

	[Fact]
	public void Test_SameTimeKeepsArrivalOrder()
	{
		for (int i = 0; i < 9; i++)
		{
			_history.Add(Log(i, 1));
			Show();
		}

		Assert.Equal(Enumerable.Range(0, 9).Select(i => i.ToString()), _shown);
	}

	[Fact]
	public void Test_FullHistoryIsTrimmedInBatches()
	{
		const int Total = 40000;
		int replaced = 0;
		for (int i = 0; i < Total; i++)
		{
			_history.Add(Log(i, i));
			if (Show()) replaced++;
		}

		Assert.InRange(_history.Count, ConsoleLogHistory.MaxLogLength, ConsoleLogHistory.MaxLogLength + ConsoleLogHistory.TrimLength);
		Assert.Equal(Enumerable.Range(Total - _history.Count, _history.Count).Select(i => i.ToString()), _shown);
		Assert.InRange(replaced, 1, Total / ConsoleLogHistory.TrimLength);
	}
}
