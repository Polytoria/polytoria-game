// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;

namespace Polytoria.Shared.Misc;

/// <summary>
/// Callbacks to run every tick, in the order they were added. As with a multicast delegate, changes during a run apply
/// to the next one: an added callback waits for it, a removed one is still called. Removing one does not copy the list.
/// </summary>
public sealed class ProcessList
{
	private readonly List<Entry> _entries = [];
	private bool _hasRemoved;
	private bool _isRunning;

	public Entry Add(Action<double> callback)
	{
		Entry entry = new(callback);
		_entries.Add(entry);
		return entry;
	}

	public void Remove(Entry entry)
	{
		entry.IsRemoved = true;
		_hasRemoved = true;
	}

	public void Run(double delta)
	{
		// A nested run must not move the entries of the outer one, so it still calls those removed since then
		bool isNested = _isRunning;
		if (_hasRemoved && !isNested)
		{
			_entries.RemoveAll(static entry => entry.IsRemoved);
			_hasRemoved = false;
		}

		_isRunning = true;
		try
		{
			int count = _entries.Count;
			for (int i = 0; i < count; i++)
			{
				_entries[i].Callback(delta);
			}
		}
		finally
		{
			_isRunning = isNested;
		}
	}

	public sealed class Entry
	{
		internal Action<double> Callback { get; }
		internal bool IsRemoved { get; set; }

		internal Entry(Action<double> callback)
		{
			Callback = callback;
		}
	}
}
