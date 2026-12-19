// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Generic;

namespace Polytoria.Shared;

public static class CommandLineArgs
{
	public static Dictionary<string, string> Parse(string[] args)
	{
		Dictionary<string, string> result = [];

		for (int i = 0; i < args.Length; i++)
		{
			string arg = args[i];

			if (arg.StartsWith('-'))
			{
				string key = arg.TrimStart('-');
				string value = "";

				if (i + 1 < args.Length && !args[i + 1].StartsWith('-'))
				{
					value = args[i + 1];
					i++;
				}

				result[key] = value;
			}
		}

		return result;
	}
}
