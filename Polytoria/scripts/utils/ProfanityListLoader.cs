// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Shared;
using System;
using System.IO;
using System.Threading.Tasks;

namespace Polytoria.Utils;

/// <summary>
/// Downloads the profanity list, one request at a time, and retries until the first list has arrived.
/// </summary>
/// <param name="download">Returns the list with one entry per line</param>
/// <param name="wait">Waits for a number of seconds</param>
public sealed class ProfanityListLoader(Func<Task<string>> download, Func<float, Task> wait)
{
	private const float MinRetrySec = 5;
	private const float MaxRetrySec = 60;

	private bool _loading;

	/// <summary>
	/// The matcher for the latest list, null until a list has arrived
	/// </summary>
	public ProfanityMatcher? Matcher { get; private set; }

	/// <summary>
	/// Longest time one download may take. Without a limit, a request that gets no answer would block all later ones.
	/// Loading a large world holds up the download, so this is much longer than the request itself takes.
	/// </summary>
	public TimeSpan DownloadTimeout { get; init; } = TimeSpan.FromMinutes(2);

	public event Action? Loaded;

	/// <summary>
	/// Gets the current list. Does nothing if a download or retry is already running.
	/// </summary>
	public async Task Load()
	{
		if (_loading) return;
		_loading = true;

		try
		{
			float retrySec = MinRetrySec;
			while (!await TryDownload() && Matcher == null)
			{
				await wait(retrySec);
				retrySec = Math.Min(retrySec * 2, MaxRetrySec);
			}
		}
		finally
		{
			_loading = false;
		}
	}

	private async Task<bool> TryDownload()
	{
		try
		{
			string list = await download().WaitAsync(DownloadTimeout);
			string[] entries = list.Split('\n', StringSplitOptions.RemoveEmptyEntries);
			if (entries.Length == 0) throw new InvalidDataException("The profanity list is empty");
			Matcher = new ProfanityMatcher(entries);
		}
		catch (Exception err)
		{
			PT.PrintErr("Failed to get profanity list: ", err);
			return false;
		}

		try
		{
			Loaded?.Invoke();
		}
		catch (Exception err)
		{
			PT.PrintErr("Failed to apply profanity list: ", err);
		}
		return true;
	}
}
