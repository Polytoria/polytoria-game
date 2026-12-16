// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Scripting;
using Polytoria.Shared;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Polytoria.Datamodel.Creator;

[Static("History")]
[ExplorerExclude]
[SaveIgnore]
public sealed partial class CreatorHistory : Instance
{
	private const float DeleteTimeoutSec = 60;
	private HistoryAction? _currentAction = null;
	private bool _isReplaying;
	private readonly Stack<HistoryAction> _undoStack = new();
	private readonly Stack<HistoryAction> _redoStack = new();

	public void Undo()
	{
		if (_undoStack.Count == 0)
		{
			return;
		}

		HistoryAction action = _undoStack.Pop();
		_isReplaying = true;

		for (int index = action.UndoCallbacks.Count - 1; index >= 0; index--)
		{
			try
			{
				action.UndoCallbacks[index]?.Invoke();
			}
			catch (Exception ex)
			{
				PT.PrintErr(ex);
			}
		}

		_isReplaying = false;
		_redoStack.Push(action);
		CreatorService.Interface.StatusBar?.SetStatus("Undo " + action.Title);
	}

	public void Redo()
	{
		if (_redoStack.Count == 0)
		{
			return;
		}

		HistoryAction action = _redoStack.Pop();
		_isReplaying = true;

		foreach (PTCallback callback in action.DoCallbacks)
		{
			try
			{
				callback?.Invoke();
			}
			catch (Exception ex)
			{
				PT.PrintErr(ex);
			}
		}

		_isReplaying = false;
		_undoStack.Push(action);
		CreatorService.Interface.StatusBar?.SetStatus("Redo " + action.Title);
	}

	[ScriptMethod]
	public void NewAction(string title)
	{
		if (_isReplaying) return;
		_currentAction = new HistoryAction { Title = title };
	}

	[ScriptMethod]
	public void AddDoCallback(PTCallback callback)
	{
		if (_isReplaying) return;
		if (_currentAction == null)
		{
			throw new InvalidOperationException(
				"No action in progress. Call NewAction() first.");
		}

		ArgumentNullException.ThrowIfNull(callback);

		_currentAction.DoCallbacks.Add(callback);
	}

	[ScriptMethod]
	public void AddUndoCallback(PTCallback callback)
	{
		if (_isReplaying) return;
		if (_currentAction == null)
		{
			throw new InvalidOperationException(
				"No action in progress. Call NewAction() first.");
		}

		ArgumentNullException.ThrowIfNull(callback);

		_currentAction.UndoCallbacks.Add(callback);
	}

	[ScriptMethod]
	public void CommitAction()
	{
		if (_isReplaying) return;
		if (_currentAction == null)
		{
			throw new InvalidOperationException(
				"No action to commit. Call NewAction() first.");
		}

		if (_currentAction.DoCallbacks.Count == 0)
		{
			throw new InvalidOperationException(
				"Action must have at least one 'do' callback.");
		}

		if (_currentAction.UndoCallbacks.Count == 0)
		{
			throw new InvalidOperationException(
				"Action must have at least one 'undo' callback.");
		}

		HistoryAction action = _currentAction;
		_currentAction = null;

		// invalidates redo history
		_redoStack.Clear();
		_undoStack.Push(action);

		_isReplaying = true;
		foreach (PTCallback callback in action.DoCallbacks)
		{
			try
			{
				callback?.Invoke();
			}
			catch (Exception ex)
			{
				PT.PrintErr(ex);
			}
		}
		_isReplaying = false;
	}

	public void CancelAction()
	{
		_currentAction = null;
	}

	/// <summary>
	/// Group the instances and add to history
	/// </summary>
	/// <param name="instances"></param>
	public void GroupInstances(Instance[] instances, GroupAsEnum asWhat = GroupAsEnum.Model)
	{
		Instance[] originalInstances = instances;
		Instance? groupedModel = null;

		NewAction("Group instances");

		AddDoCallback(new((_) =>
		{
			groupedModel = Root.CreatorContext.Selections.GroupInstances(originalInstances, asWhat);
		}));

		AddUndoCallback(new((_) =>
		{
			if (groupedModel != null)
			{
				originalInstances = Root.CreatorContext.Selections.UngroupModel(groupedModel);
			}
		}));

		CommitAction();
	}

	/// <summary>
	/// Ungroup the instances and add to history
	/// </summary>
	/// <param name="instances"></param>
	public void UngroupInstances(Instance[] instances)
	{
		Instance[] originalModels = instances;
		Instance[]? ungroupedChildren = null;

		GroupAsEnum ungroupType = instances.Length > 0 ? GetGroupAsEnum(instances[0]) : GroupAsEnum.Model;

		NewAction("Ungroup instances");

		AddDoCallback(new((_) =>
		{
			ungroupedChildren = Root.CreatorContext.Selections.UngroupModels(originalModels);
		}));

		AddUndoCallback(new((_) =>
		{
			if (ungroupedChildren != null)
			{
				originalModels = [Root.CreatorContext.Selections.GroupInstances(ungroupedChildren, ungroupType)];
			}
		}));

		CommitAction();
	}

	private static GroupAsEnum GetGroupAsEnum(Instance instance) => instance switch
	{
		RigidBody => GroupAsEnum.RigidBody,
		Folder => GroupAsEnum.Folder,
		_ => GroupAsEnum.Model,
	};

	public void ToggleLockedDynamics(Dynamic[] dyns)
	{
		NewAction("Toggle lock dynamics");

		AddDoCallback(new((_) =>
		{
			CreatorSelections.ToggleLockDynamics(dyns);
		}));

		AddUndoCallback(new((_) =>
		{
			CreatorSelections.ToggleLockDynamics(dyns);
		}));

		CommitAction();
	}

	public void DuplicateInstances(Instance[] instances)
	{
		Root.CreatorContext.Gizmos.PauseDrag();

		Instance[]? child = null;

		NewAction("Duplicate instances");
		AddDoCallback(new((_) =>
		{
			child = Root.CreatorContext.Selections.DuplicateInstances(instances);
		}));

		AddUndoCallback(new((_) =>
		{
			if (child != null)
			{
				foreach (Instance instance in child)
				{
					instance.Delete();
				}
			}
		}));
		CommitAction();

		Root.CreatorContext.Gizmos.ResumeDrag();
	}

	public void DeleteInstances(Instance[] instances)
	{
		CreatorSelections selections = Root.CreatorContext.Selections;
		List<DeleteData> deletes = [];
		bool undoAble = true;

		foreach (Instance instance in instances)
		{
			deletes.Add(new()
			{
				OriginName = instance.Name,
				Object = instance,
				Parent = instance.Parent!,
				Index = instance.Index
			});
		}

		Timer purgeTimer = new() { OneShot = true };
		GDNode.AddChild(purgeTimer, @internal: Node.InternalMode.Back);
		purgeTimer.Timeout += () =>
		{
			undoAble = false;
			foreach (DeleteData d in deletes)
			{
				d.Object.Delete();
			}
			purgeTimer.QueueFree();
		};

		NewAction("Delete instances");
		AddDoCallback(new((_) =>
		{
			if (!undoAble) return;
			purgeTimer.Start(DeleteTimeoutSec);
			foreach (DeleteData d in deletes)
			{
				d.Object.Parent = d.Object.Root.TemporaryContainer;
				d.Object.Name = d.OriginName + "_DELETED";
				selections.Deselect(d.Object);
			}
		}));

		AddUndoCallback(new((_) =>
		{
			if (!undoAble) return;
			purgeTimer.Stop();
			selections.DeselectAll();
			foreach (DeleteData d in deletes.OrderBy(entry => entry.Index))
			{
				d.Object.Parent = d.Parent;
				d.Object.Name = d.OriginName;
				d.Parent.MoveChild(d.Object, d.Index);
				selections.Select(d.Object);
			}
		}));

		CommitAction();
	}

	public void CreateInstances(Instance[] instances, Instance parent) =>
		CreateInstances(instances, Array.ConvertAll(instances, _ => parent));
	
	public void CreateInstances(Instance[] instances, Instance[] parents, string title = "Create instances")
	{
		for (int index = 0; index < instances.Length; index++)
		{
			instances[index].Parent = parents[index];
		}
		CreatorSelections selections = Root.CreatorContext.Selections;
		bool undoAble = true;

		Timer purgeTimer = new() { OneShot = true };
		GDNode.AddChild(purgeTimer, @internal: Node.InternalMode.Back);
		purgeTimer.Timeout += () =>
		{
			undoAble = false;
			foreach (Instance instance in instances)
			{
				instance.Delete();
			}
			purgeTimer.QueueFree();
		};

		NewAction(title);

		AddDoCallback(new((_) =>
		{
			if (!undoAble) return;
			purgeTimer.Stop();
			for (int index = 0; index < instances.Length; index++)
			{
				instances[index].Parent = parents[index];
				instances[index].Name = instances[index].Name.TrimSuffix("_DELETED");
				selections.Select(instances[index]);
			}
		}));

		AddUndoCallback(new((_) =>
		{
			if (!undoAble) return;
			purgeTimer.Start(DeleteTimeoutSec);
			selections.DeselectAll();

			foreach (Instance instance in instances)
			{
				instance.Parent = instance.Root.TemporaryContainer;
				instance.Name += "_DELETED";
				selections.Deselect(instance);
			}
		}));

		CommitAction();
	}

	public void RenameInstance(Instance instance, string newName)
	{
		string oldName = instance.Name;

		NewAction("Rename instance");

		AddDoCallback(new((_) =>
		{
			instance.Name = newName;
		}));

		AddUndoCallback(new((_) =>
		{
			instance.Name = oldName;
		}));

		CommitAction();
	}

	private struct DeleteData
	{
		public string OriginName;
		public Instance Object;
		public Instance Parent;
		public int Index;
	}

	private class HistoryAction
	{
		public string Title { get; set; } = "";
		public List<PTCallback> DoCallbacks { get; set; } = [];
		public List<PTCallback> UndoCallbacks { get; set; } = [];
	}

	public enum GroupAsEnum
	{
		Model,
		Folder,
		RigidBody
	}
}
