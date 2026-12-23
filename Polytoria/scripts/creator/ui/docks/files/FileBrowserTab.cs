// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Shared;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Polytoria.Creator.UI;

public partial class FileBrowserTab : Control
{
	private const string FileBrowserIconsPath = "res://assets/textures/creator/filebrowser/icons/";
	[Export] public FileBrowserTree BrowserTree = null!;
	[Export] public LineEdit SearchEdit = null!;
	public HashSet<string> AutoSelects => BrowserTree.AutoSelects;
	public CreatorSession Session = null!;
	private readonly HashSet<string> _uncollapsedItems = [];
	private readonly Dictionary<string, Texture2D> _icons = [];
	private List<FileRow> _shownFiles = [];

	private readonly string[] HiddenPaths = [
		".poly/",
		"lua_clue/",
		Globals.ProjectIndexName
	];

	private readonly string[] HiddenExtensions = [
		"meta",
	];

	public override void _Ready()
	{
		base._Ready();
		BrowserTree.Session = Session;
		BrowserTree.ItemCollapsed += OnItemCollapsed;
		SearchEdit.TextChanged += OnSearch;
	}

	private void OnSearch(string newText)
	{
		BrowserTree.Search(newText);
	}

	public void RenameSelected()
	{
		BrowserTree.EditSelected(true);
	}

	private void OnItemCollapsed(TreeItem item)
	{
		if (item.HasMeta("path"))
		{
			string path = (string)item.GetMeta("path", "");
			if (item.Collapsed)
			{
				_uncollapsedItems.Remove(path);
			}
			else
			{
				_uncollapsedItems.Add(path);
			}
		}
	}

	public void ScanRootFolder()
	{
		// Call in next frame for all file updates
		Callable.From(() =>
		{
			// The session can be closed in the meantime
			if (!IsInstanceValid(this)) return;

			List<FileRow> files = [new("", "Root", true, -1)];
			ListFolder(new DirectoryInfo(Session.ProjectFolderPath), 0, files);

			if (AutoSelects.Count == 0 && !BrowserTree.IsOutdated && files.SequenceEqual(_shownFiles)) return;
			_shownFiles = files;

			BrowserTree.Clear();
			BrowserTree.FileToItem.Clear();
			BrowserTree.ItemToFile.Clear();
			BrowserTree.SearchItems.Clear();

			TreeItem[] items = new TreeItem[files.Count];
			for (int i = 0; i < files.Count; i++)
			{
				int parent = files[i].Parent;
				items[i] = CreateItem(files[i], parent == -1 ? null : items[parent]);
			}

			BrowserTree.IsOutdated = false;
			AutoSelects.Clear();
			BrowserTree.Search(SearchEdit.Text);
		}).CallDeferred();
	}

	/// <summary>
	/// Add everything that is not hidden in a folder, parents come before their children
	/// </summary>
	private void ListFolder(DirectoryInfo folder, int parent, List<FileRow> files)
	{
		string relativeFolder = files[parent].Path;
		FileSystemInfo[] entries = folder.GetFileSystemInfos();

		foreach (DirectoryInfo subfolder in entries.OfType<DirectoryInfo>())
		{
			string relativePath = relativeFolder + subfolder.Name + "/";
			if (IsHidden(relativePath)) continue;

			files.Add(new(relativePath, subfolder.Name, true, parent));
			ListFolder(subfolder, files.Count - 1, files);
		}
		foreach (FileInfo file in entries.OfType<FileInfo>())
		{
			string relativePath = relativeFolder + file.Name;
			if (IsHidden(relativePath)) continue;

			files.Add(new(relativePath, file.Name, false, parent));
		}
	}

	private bool IsHidden(string relativePath)
	{
		return relativePath.StartsWith('.') || HiddenPaths.Contains(relativePath) || HiddenExtensions.Contains(relativePath.GetExtension());
	}

	private TreeItem CreateItem(FileRow file, TreeItem? parent)
	{
		bool isRoot = parent == null;

		TreeItem item = BrowserTree.CreateItem(parent);
		item.SetMeta("path", file.Path);
		item.Collapsed = !isRoot && !_uncollapsedItems.Contains(file.Path);
		item.SetText(0, file.Name);
		item.SetIcon(0, GetIcon(file));
		item.SetIconMaxWidth(0, 24);

		if (AutoSelects.Contains(file.Path))
		{
			item.Select(0);
			item.UncollapseTree();
		}

		if (!isRoot)
		{
			BrowserTree.SearchItems[file.Path] = item;
		}

		BrowserTree.FileToItem[file.Path] = item;
		BrowserTree.ItemToFile[item] = file.Path;

		return item;
	}

	private Texture2D GetIcon(FileRow file)
	{
		string iconName = file.Path switch
		{
			Globals.ProjectMetaFileName => "polytoria",
			Globals.ProjectInputMapName => "input.json",
			_ => file.IsFolder ? "folder" : file.Path.GetExtension()
		};

		if (!_icons.TryGetValue(iconName, out Texture2D? icon))
		{
			string iconPath = FileBrowserIconsPath.PathJoin(iconName) + ".svg";
			if (!ResourceLoader.Exists(iconPath)) iconPath = FileBrowserIconsPath.PathJoin("unknown.svg");

			icon = GD.Load<Texture2D>(iconPath);
			_icons[iconName] = icon;
		}
		return icon;
	}

	private readonly record struct FileRow(string Path, string Name, bool IsFolder, int Parent);
}
