// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Datamodel;
using Polytoria.Datamodel.Creator;
using Polytoria.Shared;
using Polytoria.Utils;
using System.Collections.Generic;

namespace Polytoria.Creator.UI;

public sealed partial class Explorer : TabContainer
{
	private const string ExplorerTabPath = "res://scenes/creator/docks/explorer/explorer_tab.tscn";
	public static Explorer Singleton { get; private set; } = null!;
	public Explorer()
	{
		Singleton = this;
	}

	private static readonly Dictionary<Instance, TreeItem> _instanceToItem = [];
	private static readonly Dictionary<TreeItem, Instance> _itemToInstance = [];
	private static readonly Dictionary<TreeItem, ItemState> _itemStates = [];
	private static readonly HashSet<Instance> _staleLabels = [];
	private static readonly Dictionary<World, ExplorerTab> _gameToTab = [];
	private readonly Dictionary<Instance, List<Instance>> _pendingChildren = [];

	// Flag to prevent recursive selection
	private static bool _isUpdatingSelection = false;

	public static World? CurrentRoot { get; private set; }

	private const float DisabledScriptIcon = 0.45f;

	/// <summary>
	/// What decides if a row is shown, kept here because asking the tree for it is slow
	/// </summary>
	private sealed class ItemState
	{
		/// <summary>
		/// The instance was taken out of the shown world, for example by a delete that can be undone
		/// </summary>
		public bool ForceInvisible;
		public bool ModelNonEditable;
		public bool Visible = true;

		/// <summary>
		/// The text was set while the row was hidden, which the tree does not show later on
		/// </summary>
		public bool LabelStale;
	}

	private static string GetExplorterLabel(Instance instance)
	{
		if (instance is Datamodel.Script script && !script.IsEnabled)
		{
			return $"{script.Name} (Disabled)";

		}
		return instance.Name;
	}

	private static void RefreshScriptItem(Instance instance, TreeItem item)
	{
		if (instance is not Datamodel.Script script) return;

		item.SetIconModulate(0, script.IsEnabled ? Colors.White : new Color(1, 1, 1, DisabledScriptIcon));
	}

	public static void RefreshTreeItem(Datamodel.Script script)
	{
		if (!_instanceToItem.TryGetValue(script, out TreeItem? item))
		{
			return;
		}

		RefreshLabel(script, item);
	}

	private static void RefreshLabel(Instance instance, TreeItem item)
	{
		item.SetText(0, GetExplorterLabel(instance));
		RefreshScriptItem(instance, item);
		ItemState state = _itemStates[item];
		state.LabelStale = !state.Visible;
	}

	public void SwitchTo(World? game)
	{
		CurrentRoot = game;
		CurrentTab = game == null ? -1 : GetTabIdxFromControl(GetTabFromRoot(game));
	}

	public void Insert(Instance instance)
	{
		// If already exists, return
		if (_instanceToItem.ContainsKey(instance)) return;

		// If excluded from explorer, return
		if (IsExcluded(instance))
		{
			return;
		}

		// Check if any parent in the hierarchy is excluded
		if (HasExcludedAncestor(instance))
		{
			return;
		}

		if (instance.Parent != null && !_instanceToItem.ContainsKey(instance.Parent))
		{
			// Parent doesn't exist yet, queue this instance
			if (!_pendingChildren.ContainsKey(instance.Parent))
				_pendingChildren[instance.Parent] = [];

			_pendingChildren[instance.Parent].Add(instance);
			return;
		}

		ExplorerTree? rootTree = GetTreeFromRoot(instance.Root);
		TreeItem item;
		if (instance is World game)
		{
			ExplorerTab tree = Globals.CreateInstanceFromScene<ExplorerTab>(ExplorerTabPath);
			_gameToTab[game] = tree;
			tree.Root = game;
			tree.Tree.Root = game;
			tree.Tree.MultiSelected += OnMultiSelect;
			tree.Tree.ItemEdited += OnItemEdited;

			item = tree.Tree.CreateItem();
			AddChild(tree);
			rootTree = tree.Tree;
		}
		else
		{
			if (instance.Parent == null)
			{
				PT.Print(instance.Name, " no parent");
				return;
			}
			TreeItem parentItem = _instanceToItem[instance.Parent];
			item = parentItem.CreateChild();
			item.Collapsed = true;

			// Renameable
			if (!instance.GetType().IsDefinedCached(typeof(StaticAttribute), true) && instance is not Datamodel.Script)
			{
				item.SetEditable(0, true);
			}
		}

		item.SetIcon(0, Globals.LoadIcon(instance.ClassName));
		item.SetText(0, GetExplorterLabel(instance));

		_instanceToItem[instance] = item;
		_itemToInstance[item] = instance;
		_itemStates[item] = new();
		Rename(instance);

		RefreshLinked(instance);
		RefreshScriptItem(instance, item);
		if (instance is Dynamic dyn)
		{
			RefreshLocked(dyn);
		}

		if (rootTree != null)
		{
			rootTree.InstanceToItem[instance] = item;
			rootTree.ItemToInstance[item] = instance;
		}

		// Check if any children were waiting for this instance
		if (_pendingChildren.TryGetValue(instance, out List<Instance>? children))
		{
			foreach (Instance child in children)
			{
				Insert(child); // recursively insert queued children
			}
			_pendingChildren.Remove(instance);
		}
	}

	private static bool IsExcluded(Instance instance) => instance.GetType().IsDefinedCached(typeof(ExplorerExcludeAttribute), true);

	private static bool HasExcludedAncestor(Instance instance)
	{
		Instance? current = instance.Parent;
		while (current != null)
		{
			if (IsExcluded(current))
			{
				return true;
			}
			current = current.Parent;
		}
		return false;
	}


	public static ExplorerTree? GetCurrentTree()
	{
		if (CurrentRoot == null) { return null; }
		return GetTreeFromRoot(CurrentRoot);
	}

	public static ExplorerTree? GetTreeFromRoot(World root)
	{
		if (root == null) return null;
		if (_gameToTab.TryGetValue(root, out ExplorerTab? tab))
		{
			return tab.Tree;
		}
		return null;
	}

	public static ExplorerTab? GetTabFromRoot(World root)
	{
		if (root == null) return null;
		if (_gameToTab.TryGetValue(root, out ExplorerTab? tab))
		{
			return tab;
		}
		return null;
	}

	public static void Remove(Instance instance)
	{
		if (_instanceToItem.Remove(instance, out TreeItem? item))
		{
			_itemToInstance.Remove(item);
			_itemStates.Remove(item);
			ExplorerTab? tree = GetTabFromRoot(instance.Root);
			if (tree != null)
			{
				tree.Tree.InstanceToItem.Remove(instance);
				tree.Tree.ItemToInstance.Remove(item);
			}

			if (instance is World game)
			{
				_gameToTab.Remove(game);
				Properties.Remove(game);
				if (tree != null)
				{
					tree.QueueFree();
					tree.Dispose();
				}
			}
			else if (IsInstanceValid(item))
			{
				item.Free();
			}
		}
	}

	public static Instance? GetInstanceFromTreeItem(TreeItem item)
	{
		if (_itemToInstance.TryGetValue(item, out Instance? instance))
		{
			return instance;
		}
		return null;
	}

	public static TreeItem? GetTreeItemFromInstance(Instance item)
	{
		if (_instanceToItem.TryGetValue(item, out TreeItem? instance))
		{
			return instance;
		}
		return null;
	}

	/// <summary>
	/// Update the text of the row at the end of the frame, the name can still change while an instance enters the tree
	/// </summary>
	public static void Rename(Instance instance)
	{
		if (!_instanceToItem.ContainsKey(instance)) return;

		if (_staleLabels.Count == 0) Callable.From(RefreshStaleLabels).CallDeferred();
		_staleLabels.Add(instance);
	}

	private static void RefreshStaleLabels()
	{
		Instance[] instances = [.. _staleLabels];
		_staleLabels.Clear();

		foreach (Instance instance in instances)
		{
			if (instance.IsDeleted || !_instanceToItem.TryGetValue(instance, out TreeItem? item) || !IsInstanceValid(item)) continue;

			RefreshLabel(instance, item);
		}
	}

	/// <summary>
	/// Move the row to the place the instance has among its siblings. It is placed after the row of the previous sibling
	/// and not by index, because siblings can have no row and rows of deleted instances stay in the tree.
	/// </summary>
	public static void Move(Instance instance)
	{
		if (instance.Parent == null || !_instanceToItem.TryGetValue(instance, out TreeItem? item)) return;

		TreeItem parent = item.GetParent();
		TreeItem? previous = GetPreviousSiblingItem(instance, parent);
		if (item.GetPrev() == previous) return;

		bool collapseState = item.Collapsed;
		if (previous != null)
		{
			item.MoveAfter(previous);
		}
		else
		{
			item.MoveBefore(parent.GetFirstChild());
		}

		item.Collapsed = collapseState;
		ExplorerTree tree = (ExplorerTree)item.GetTree();
		tree.ScrollToItemFrame(item);
	}

	private static TreeItem? GetPreviousSiblingItem(Instance instance, TreeItem parent)
	{
		List<Instance> siblings = instance.Parent!.Children;
		for (int i = instance.Index - 1; i >= 0; i--)
		{
			if (_instanceToItem.TryGetValue(siblings[i], out TreeItem? item) && item.GetParent() == parent) return item;
		}
		return null;
	}

	public static void Reparent(Instance instance, Instance to)
	{
		if (!_instanceToItem.TryGetValue(instance, out TreeItem? item))
			return;

		if (!_instanceToItem.TryGetValue(to, out TreeItem? newParent))
		{
			_itemStates[item].ForceInvisible = true;
			RefreshTreeItemVisibility(item);
			return;
		}

		// A new parent adds the instance at the end of its children, which is also where a new row already is
		TreeItem? oldParent = item.GetParent();
		if (oldParent != newParent || item.GetNext() != null)
		{
			oldParent?.RemoveChild(item);
			newParent.AddChild(item);
		}

		_itemStates[item].ForceInvisible = false;
		RefreshTreeItemVisibility(item);
		Rename(instance);
	}

	private static void RefreshTreeItemVisibility(TreeItem item)
	{
		ItemState state = _itemStates[item];
		SetVisible(item, state, !state.ForceInvisible && !state.ModelNonEditable);
	}

	private static void SetVisible(TreeItem item, ItemState state, bool visible)
	{
		if (state.Visible == visible) return;

		state.Visible = visible;
		item.Visible = visible;
		if (visible && state.LabelStale) Rename(_itemToInstance[item]);
	}

	/// <summary>
	/// Show only the rows of the given instances, or all rows again if there are none given
	/// </summary>
	internal static void Filter(ExplorerTree tree, HashSet<Instance>? shown)
	{
		foreach ((Instance instance, TreeItem item) in tree.InstanceToItem)
		{
			ItemState state = _itemStates[item];
			bool passes = shown?.Contains(instance) ?? !state.ModelNonEditable;
			SetVisible(item, state, passes && !state.ForceInvisible);
		}
	}

	/// <summary>
	/// False for instances without a row and for those that were deleted, also with an ancestor, but can come back with an undo
	/// </summary>
	internal static bool IsInWorld(Instance instance)
	{
		for (Instance? current = instance; current != null; current = current.Parent)
		{
			if (!_instanceToItem.TryGetValue(current, out TreeItem? item) || _itemStates[item].ForceInvisible) return false;
		}
		return true;
	}

	public static void Select(Instance instance)
	{
		if (_instanceToItem.TryGetValue(instance, out TreeItem? item))
		{
			if (_isUpdatingSelection)
				return;

			_isUpdatingSelection = true;
			try
			{
				item.Select(0);

				// Uncollapse tree to reveal this item
				TreeItem? parent = item.GetParent();
				while (parent != null)
				{
					parent.Collapsed = false;
					parent = parent.GetParent();
				}

				ExplorerTree tree = (ExplorerTree)item.GetTree();
				tree.ScrollToItemFrame(item);
			}
			finally
			{
				_isUpdatingSelection = false;
			}
		}
	}

	public static void RefreshLinked(Instance instance)
	{
		if (_instanceToItem.TryGetValue(instance, out TreeItem? item))
		{
			int linkButton = item.GetButtonById(0, 1);
			if (linkButton == -1 && instance.LinkedModel != null)
			{
				item.AddButton(0, Globals.LoadUIIcon("link"), 1, tooltipText: $"Linked Model ({instance.LinkedModel.LinkedPath})");
			}
			else if (linkButton != -1 && instance.LinkedModel == null)
			{
				item.EraseButton(0, linkButton);
			}

			if (instance.LinkedModel != null)
			{
				foreach (Instance ch in instance.ModelChildren)
				{
					TreeItem? i = GetTreeItemFromInstance(ch);
					if (i != null)
					{
						MarkTreeItemEditable(i, instance.EditableChildren);
					}
				}
			}

			if (instance.ModelRoot != null)
			{
				MarkTreeItemEditable(item, instance.ModelRoot.EditableChildren);
			}
			else
			{
				_itemStates[item].ModelNonEditable = false;
				RefreshTreeItemVisibility(item);
				item.ClearCustomColor(0);
			}
		}
	}

	public static void RefreshLocked(Dynamic dyn)
	{
		if (_instanceToItem.TryGetValue(dyn, out TreeItem? item))
		{
			int lockButton = item.GetButtonById(0, 2);
			if (lockButton == -1 && dyn.Locked)
			{
				item.AddButton(0, Globals.LoadUIIcon("lock"), 2, tooltipText: "Locked");
			}
			else if (lockButton != -1 && !dyn.Locked)
			{
				item.EraseButton(0, lockButton);
			}
		}
	}

	private static void MarkTreeItemEditable(TreeItem item, bool to)
	{
		_itemStates[item].ModelNonEditable = !to;
		RefreshTreeItemVisibility(item);
		if (to)
		{
			item.SetCustomColor(0, new("#FFBC58"));
		}
		else
		{
			item.ClearCustomColor(0);
		}
	}

	public static void Deselect(Instance instance)
	{
		if (_instanceToItem.TryGetValue(instance, out TreeItem? item) && item != null)
		{
			if (_isUpdatingSelection)
				return;

			_isUpdatingSelection = true;
			try
			{
				item.Deselect(0);
			}
			finally
			{
				_isUpdatingSelection = false;
			}
		}
	}

	private void OnMultiSelect(TreeItem item, long _, bool selected)
	{
		if (_isUpdatingSelection)
			return;

		Instance instance = _itemToInstance[item];

		if (selected && !Input.IsKeyPressed(Key.Ctrl) && !Input.IsKeyPressed(Key.Shift))
		{
			CurrentRoot?.CreatorContext.Selections.DeselectAll();
		}

		_isUpdatingSelection = true;
		try
		{
			if (selected)
			{
				CurrentRoot?.CreatorContext.Selections.Select(instance);
			}
			else
			{
				CurrentRoot?.CreatorContext.Selections.Deselect(instance);
			}
		}
		finally
		{
			_isUpdatingSelection = false;
		}
	}

	private void OnItemEdited()
	{
		ExplorerTree currentTree = GetCurrentTree()!;

		TreeItem targetItem = currentTree.GetEdited();
		Instance? instance = GetInstanceFromTreeItem(targetItem);

		if (instance == null) return;
		string newName = targetItem.GetText(0);
		try
		{
			currentTree.Root.CreatorContext.History.RenameInstance(instance, newName);
		}
		catch (System.Exception ex)
		{
			CreatorService.Interface.PopupAlert(ex.Message, "Error renaming instance");
		}

		// Lastly update the name in-case name got rejected
		Callable.From(() =>
		{
			targetItem.SetText(0, GetExplorterLabel(instance));
			RefreshScriptItem(instance, targetItem);
		}).CallDeferred();
	}
}
