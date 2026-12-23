// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Formats;
using System;
using System.Collections.Generic;
using System.IO;

namespace Polytoria.Creator;

/// <summary>
/// Keeps the .meta files of a project in line with the file index of its session
/// </summary>
internal sealed class MetaFileSync(string projectFolder)
{
	private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
		? StringComparer.OrdinalIgnoreCase
		: StringComparer.Ordinal;

	private readonly string _polyFolder = Path.GetFullPath(Path.Join(projectFolder, ".poly")) + Path.DirectorySeparatorChar;

	// Ids that were already read by .meta path, valid until the file changes
	private Dictionary<string, KnownMeta> _knownMetas = new(PathComparer);

	/// <summary>
	/// Deletes .meta files without a file, removes index entries without a file
	/// and writes the .meta files that are missing or do not match the index.
	/// </summary>
	/// <param name="indexToFile">Relative paths by index ID</param>
	/// <returns>Index IDs of all files with a .meta file by absolute path</returns>
	public Dictionary<string, string> Sync(Dictionary<string, string> indexToFile)
	{
		HashSet<string> files = new(PathComparer);
		List<FileInfo> metas = [];

		foreach (FileInfo file in new DirectoryInfo(projectFolder).EnumerateFiles("*", SearchOption.AllDirectories))
		{
			if (file.FullName.StartsWith(_polyFolder, StringComparison.OrdinalIgnoreCase)) continue;

			files.Add(file.FullName);
			if (PathComparer.Equals(file.Extension, PackedFormat.MetaExtension)) metas.Add(file);
		}

		Dictionary<string, string> fileToId = new(PathComparer);
		Dictionary<string, KnownMeta> foundMetas = new(PathComparer);
		foreach (FileInfo meta in metas)
		{
			string filePath = meta.FullName[..^PackedFormat.MetaExtension.Length];

			// The file can be created while the folder is listed
			if (!files.Contains(filePath) && !File.Exists(filePath))
			{
				meta.Delete();
				continue;
			}

			string? id = ReadId(meta);
			if (string.IsNullOrEmpty(id)) continue;

			foundMetas[meta.FullName] = new(meta.LastWriteTimeUtc, meta.Length, id);
			fileToId[filePath] = id;
		}

		// Forgets removed files, one that takes their place can have the same write time and length
		_knownMetas = foundMetas;

		List<string> staleIds = [];
		foreach ((string id, string path) in indexToFile)
		{
			string filePath = Path.GetFullPath(Path.Join(projectFolder, path));

			if (!files.Contains(filePath) && !File.Exists(filePath))
			{
				staleIds.Add(id);
				continue;
			}

			if (fileToId.TryGetValue(filePath, out string? storedId) && storedId == id) continue;

			// Opened worlds refer to the ID in the index, so it replaces a different one in the file
			PackedFormat.WriteMetaId(PackedFormat.GetMetaPath(filePath), id);
			fileToId[filePath] = id;
		}

		foreach (string id in staleIds)
			indexToFile.Remove(id);

		return fileToId;
	}

	private string? ReadId(FileInfo meta)
	{
		if (_knownMetas.TryGetValue(meta.FullName, out KnownMeta known) && known.WriteTime == meta.LastWriteTimeUtc && known.Length == meta.Length)
			return known.Id;

		return PackedFormat.ReadMetaId(meta.FullName);
	}

	private readonly record struct KnownMeta(DateTime WriteTime, long Length, string Id);
}
