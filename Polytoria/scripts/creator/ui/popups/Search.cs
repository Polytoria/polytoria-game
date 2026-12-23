using Godot;
using Polytoria.Creator.UI;
using Polytoria.Datamodel;
using Polytoria.Datamodel.Creator;
using Polytoria.Shared;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

public partial class Search : Panel
{
	private const int MaxRows = 100;

	[Export] public LineEdit searchBar = null!;
	[Export] public PackedScene searchResult = null!;
	[Export] public VBoxContainer searchResultsContainer = null!;
	[Export] public Control? loadingSpinner;

	[Export] public Label statusText = null!;

	private readonly List<Control> _rows = [];
	private List<SearchResult> searchCandidates = [];
	private List<SearchResult> searchResults = [];
	private int searchResultIndex = -1;

	private bool _searchQueued = false;
	private CancellationTokenSource? _fileScan;

	private bool _loading = false;

	public bool Loading
	{
		get => _loading;
		set
		{
			_loading = value;
			loadingSpinner?.Visible = _loading;
		}
	}

	public class SearchResult
	{
		public string Primary = null!;
		public string Location = null!;
	}


	public class InstanceSearchResult : SearchResult
	{
		public Instance ResultInstance = null!;
		public string Type = null!;
	}

	public class FileSearchResult : SearchResult
	{
		/// <summary>
		/// Only set for text files
		/// </summary>
		public string? Content;
	}

	public override void _Ready()
	{
		searchBar.TextChanged += _ => QueueSearch();
		VisibilityChanged += () =>
		{
			if (!Visible) Clear();
		};
	}

	public override void _ExitTree()
	{
		_fileScan?.Cancel();
		base._ExitTree();
	}

	public override void _Input(InputEvent @event)
	{
		if (@event.IsActionPressed("search") | (Visible && @event.IsActionPressed("toggle_menu")))
		{
			Visible = !Visible;
			if (Visible)
			{
				searchBar.GrabFocus();
				GetSearchCandidates();
			}
			GetViewport().SetInputAsHandled();
		}
		if (!Visible || ShownRows == 0)
		{
			return;
		}
		if (@event.IsActionPressed("ui_down"))
		{
			searchResultIndex++;
			if (searchResultIndex >= ShownRows)
			{
				searchResultIndex = 0;
			}
			SelectResultBasedOnIndex();
			GetViewport().SetInputAsHandled();
		}
		if (@event.IsActionPressed("ui_up"))
		{
			searchResultIndex--;
			if (searchResultIndex < 0)
			{
				searchResultIndex = ShownRows - 1;
			}
			SelectResultBasedOnIndex();
			GetViewport().SetInputAsHandled();
		}
	}

	private int ShownRows => Math.Min(searchResults.Count, MaxRows);

	private void SelectResultBasedOnIndex()
	{
		_rows[searchResultIndex].GetNode<Button>("Button").GrabFocus();
	}

	private void Clear()
	{
		_fileScan?.Cancel();
		Loading = false;
		searchBar.Text = "";
		searchCandidates = [];
		searchResults = [];
		searchResultIndex = -1;
		UpdateResults();
	}

	private void NavigateInstance(Instance instance, string prefix)
	{

		InstanceSearchResult result = new();
		result.Primary = instance.Name;
		result.Type = instance.ClassName;
		result.Location = prefix.Length > 0 ? prefix + "/" + instance.Name : instance.Name;
		result.ResultInstance = instance;
		searchCandidates.Add(result);
		var children = instance.GetChildren();
		foreach (var child in children)
		{
			NavigateInstance(child, result.Location);
		}
	}

	private async void GetSearchCandidates()
	{
		searchCandidates = [];
		var worlds = Tabs.Singleton.GetAllOpenWorlds();
		foreach (var world in worlds)
		{
			NavigateInstance(world.World, Tabs.Singleton.WorldContainerToTabTitle(world));
		}
		var path = FileBrowser.CurrentSession?.ProjectFolderPath;
		if (path == null)
		{ // skip loading file assets
			return;
		}

		CancellationTokenSource scan = new();
		_fileScan = scan;
		Loading = true;
		List<FileSearchResult> files = await Task.Run(() => SearchFiles.Collect(path, scan.Token));

		// The popup was closed in the meantime
		if (scan.IsCancellationRequested) return;

		Loading = false;
		searchCandidates.AddRange(files);

		// Keep the selected result, it can move down when files are added
		SearchResult? selected = searchResultIndex == -1 ? null : searchResults[searchResultIndex];
		RunSearch();
		if (selected != null)
		{
			searchResultIndex = searchResults.IndexOf(selected, 0, ShownRows);
			if (searchResultIndex != -1) SelectResultBasedOnIndex();
		}
	}

	private void QueueSearch()
	{
		if (_searchQueued) return;
		_searchQueued = true;
		Callable.From(() =>
		{
			_searchQueued = false;
			RunSearch();
		}).CallDeferred();
	}

	private void RunSearch()
	{
		searchResults = searchBar.Text == "" ? [] : new SearchQuery(searchBar.Text).Run(searchCandidates);
		searchResultIndex = -1;
		UpdateResults();
	}

	private void UpdateResults()
	{
		while (_rows.Count < ShownRows)
		{
			int index = _rows.Count;
			var resultNode = searchResult.Instantiate<Control>();
			resultNode.GetNode<Button>("Button").Pressed += () =>
			{
				SearchResult result = searchResults[index];
				if (result is FileSearchResult)
				{
					CreatorService.OpenFile(result.Location);
				}
				else if (result is InstanceSearchResult instanceResult)
				{
					Instance instance = instanceResult.ResultInstance;
					if (Explorer.IsInWorld(instance))
					{
						Tabs.Singleton.ShowWorld(instance.Root);
						instance.Root.CreatorContext.Selections.SelectOnly(instance);
					}
				}
				Visible = false;
			};
			searchResultsContainer.AddChild(resultNode);
			_rows.Add(resultNode);
		}

		for (int i = 0; i < _rows.Count; i++)
		{
			_rows[i].Visible = i < ShownRows;
			if (i >= ShownRows) continue;

			_rows[i].GetNode<Label>("HBoxContainer/Name").Text = searchResults[i].Primary;
			_rows[i].GetNode<Label>("HBoxContainer/Location").Text = searchResults[i].Location;
		}

		bool hasMore = searchResults.Count > MaxRows;
		statusText.Text = hasMore ? $"Showing {MaxRows} of {searchResults.Count} results" : "No Results Found";
		statusText.Visible = hasMore || (searchResults.Count == 0 && searchBar.Text != "");
	}
}
