// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Datamodel;
using System.Collections.Generic;

namespace Polytoria.Creator.UI;

public partial class ExplorerTab : Control
{
	public World Root = null!;
	[Export] public ExplorerTree Tree = null!;
	[Export] private LineEdit _searchEdit = null!;

	private bool _updateSearchDirty = false;

	public override void _Ready()
	{
		_searchEdit.TextChanged += OnSearch;
		base._Ready();
	}

	private void OnSearch(string newText)
	{
		QueueSearch();
	}

	private void QueueSearch()
	{
		_updateSearchDirty = true;
	}

	public override void _Process(double delta)
	{
		if (_updateSearchDirty)
		{
			_updateSearchDirty = false;
			Search();
		}
		base._Process(delta);
	}

	private void Search()
	{
		string query = _searchEdit.Text;
		if (query == "")
		{
			Explorer.Filter(Tree, null);
			return;
		}

		HashSet<Instance> shown = [];
		TreeItem? firstMatch = null;

		foreach ((Instance i, TreeItem item) in Tree.InstanceToItem)
		{
			if (!i.Name.Contains(query, System.StringComparison.CurrentCultureIgnoreCase) || !Explorer.IsInWorld(i)) continue;

			firstMatch ??= item;
			Instance? current = i;
			while (current != null && shown.Add(current))
			{
				current = current.Parent;
			}
		}

		Explorer.Filter(Tree, shown);

		if (firstMatch != null)
		{
			ExpandParents(firstMatch);
			Tree.ScrollToItem(firstMatch);
		}
	}

	private static void ExpandParents(TreeItem item)
	{
		TreeItem parent = item.GetParent();
		while (parent != null)
		{
			parent.Collapsed = false;
			parent = parent.GetParent();
		}
	}
}
