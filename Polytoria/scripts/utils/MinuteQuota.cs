// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;

namespace Polytoria.Utils;

/// <summary>
/// Counts uses and starts over in every clock minute
/// </summary>
internal sealed class MinuteQuota
{
	private long _minute;
	private int _used;

	public bool TryUse(int limit)
	{
		return TryUse(limit, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 60);
	}

	/// <param name="limit">Uses allowed in one minute</param>
	/// <param name="minute">Current time in whole minutes</param>
	internal bool TryUse(int limit, long minute)
	{
		if (minute != _minute)
		{
			_minute = minute;
			_used = 0;
		}

		if (_used >= limit) return false;

		_used++;
		return true;
	}
}
