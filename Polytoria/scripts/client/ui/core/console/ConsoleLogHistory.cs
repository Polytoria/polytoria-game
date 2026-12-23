// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using static Polytoria.Scripting.LogDispatcher;

namespace Polytoria.Client.UI;

/// <summary>
/// Limited list of logs in time order that knows which of them the console has already shown
/// </summary>
public sealed class ConsoleLogHistory
{
	public const int MaxLogLength = 16384;

	// The whole text has to be built again after old logs are removed, so many are removed at once
	public const int TrimLength = 1024;

	private static readonly Comparer<LogData> _timeComparer = Comparer<LogData>.Create((a, b) => a.LoggedAt.CompareTo(b.LoggedAt));

	private readonly List<LogData> _logs = [];
	private readonly HashSet<string> _logIDs = [];
	private int _shownCount = 0;

	public int Count => _logs.Count;
	public bool HasPending => _shownCount < _logs.Count;

	/// <summary>
	/// Add a log unless one with the same ID exists
	/// </summary>
	public void Add(LogData data)
	{
		if (!_logIDs.Add(data.ID)) return;

		int index = _logs.BinarySearch(data, _timeComparer);
		if (index < 0) index = ~index;

		// Logs with the same time stay in the order they arrived
		while (index < _logs.Count && _logs[index].LoggedAt == data.LoggedAt) index++;
		_logs.Insert(index, data);

		if (index < _shownCount)
		{
			_shownCount = 0;
		}

		if (_logs.Count >= MaxLogLength + TrimLength)
		{
			for (int i = 0; i < TrimLength; i++)
			{
				_logIDs.Remove(_logs[i].ID);
			}
			_logs.RemoveRange(0, TrimLength);
			_shownCount = 0;
		}
	}

	/// <summary>
	/// Get the logs that are not shown yet and count them as shown
	/// </summary>
	/// <param name="replacesText">True if the result is the whole history and the text shown so far is outdated</param>
	public ReadOnlySpan<LogData> TakePending(out bool replacesText)
	{
		int start = _shownCount;
		_shownCount = _logs.Count;
		replacesText = start == 0;
		return CollectionsMarshal.AsSpan(_logs)[start..];
	}
}
