// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Utils;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Polytoria.Creator.UI;

/// <summary>
/// Reads the files of a project for the search popup
/// </summary>
internal static class SearchFiles
{
	private const int MaxContentSize = 1048576; // 1mb
	private static readonly string[] TextExtensions = [".md", ".txt", ".ptproj", ".json", ".xml", ".lua", ".luau", ".cs"];

	/// <summary>
	/// List all files with the content of text files, stops early once cancelled
	/// </summary>
	public static List<Search.FileSearchResult> Collect(string rootPath, CancellationToken cancellationToken)
	{
		List<Search.FileSearchResult> results = [];
		CollectFolder(rootPath, new DirectoryInfo(rootPath), results, cancellationToken);
		return results;
	}

	private static void CollectFolder(string rootPath, DirectoryInfo folder, List<Search.FileSearchResult> results, CancellationToken cancellationToken)
	{
		try
		{
			foreach (FileInfo file in folder.EnumerateFiles())
			{
				if (cancellationToken.IsCancellationRequested) return;

				results.Add(new()
				{
					Primary = file.Name,
					Location = Path.GetRelativePath(rootPath, file.FullName).SanitizePath(),
					Content = ReadContent(file)
				});
			}

			foreach (DirectoryInfo subfolder in folder.EnumerateDirectories())
			{
				if (cancellationToken.IsCancellationRequested) return;

				// mainly to avoid .git and .poly dirs
				if (subfolder.Name.StartsWith('.')) continue;
				CollectFolder(rootPath, subfolder, results, cancellationToken);
			}
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			// The folder was removed meanwhile or cannot be opened, the other folders can still be searched
		}
	}

	private static string? ReadContent(FileInfo file)
	{
		if (!TextExtensions.Contains(file.Extension)) return null;

		try
		{
			return file.Length < MaxContentSize ? File.ReadAllText(file.FullName) : null;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			// In use by another program, it can still be found by its name
			return null;
		}
	}
}
