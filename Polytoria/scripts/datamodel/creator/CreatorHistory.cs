// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Scripting;
using Polytoria.Shared;
using System;

namespace Polytoria.Datamodel.Creator;

[Static("History")]
[ExplorerExclude]
[SaveIgnore]
public sealed partial class CreatorHistory : Instance
{
	private const int MaxCommands = 200;
	private readonly IHistoryCommand?[] _commands = new IHistoryCommand?[MaxCommands];
	private CallbackCommand? _currentAction;
	private int _oldest;
	private int _count;
	private int _cursor;
	private bool _isReplaying;

	public void Undo()
	{
		if (_cursor == 0) return;

		IHistoryCommand command = _commands[SlotOf(_cursor - 1)]!;
		_cursor--;
		Replay(command, apply: false);
		CreatorService.Interface.StatusBar?.SetStatus("Undo " + command.Title);
	}

	public void Redo()
	{
		if (_cursor == _count) return;

		IHistoryCommand command = _commands[SlotOf(_cursor)]!;
		_cursor++;
		Replay(command, apply: true);
		CreatorService.Interface.StatusBar?.SetStatus("Redo " + command.Title);
	}

	public override void PreDelete()
	{
		while (_count > 0)
		{
			_count--;
			DisposeAt(SlotOf(_count));
		}
		_cursor = 0;
		base.PreDelete();
	}

	private int SlotOf(int offset) => (_oldest + offset) % MaxCommands;

	private void PushCommand(IHistoryCommand command)
	{
		if (_isReplaying) return;

		// Anything past the cursor is redo history
		while (_count > _cursor)
		{
			_count--;
			DisposeAt(SlotOf(_count));
		}

		if (_count == MaxCommands)
		{
			DisposeAt(_oldest);
			_oldest = (_oldest + 1) % MaxCommands;
			_count--;
			_cursor--;
		}

		_commands[SlotOf(_count)] = command;
		_count++;
		_cursor++;
		Replay(command, apply: true);
	}

	private void Replay(IHistoryCommand command, bool apply)
	{
		_isReplaying = true;
		try
		{
			if (apply) command.Apply();
			else command.Revert();
		}
		catch (Exception ex)
		{
			PT.PrintErr(ex);
		}
		finally
		{
			_isReplaying = false;
		}
	}

	private void DisposeAt(int slot)
	{
		IHistoryCommand? command = _commands[slot];
		_commands[slot] = null;

		try
		{
			command?.Dispose();
		}
		catch (Exception ex)
		{
			PT.PrintErr(ex);
		}
	}

	[ScriptMethod]
	public void NewAction(string title)
	{
		if (_isReplaying) return;
		_currentAction = new CallbackCommand(title);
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

		CallbackCommand action = _currentAction;
		_currentAction = null;
		PushCommand(action);
	}

	public void CancelAction()
	{
		_currentAction = null;
	}

	/// <summary>
	/// Group the instances and add to history
	/// </summary>
	/// <param name="instances"></param>
	public void GroupInstances(Instance[] instances, GroupAsEnum asWhat = GroupAsEnum.Model) =>
		PushCommand(new GroupInstancesCommand(Root.CreatorContext.Selections, instances, asWhat));

	/// <summary>
	/// Ungroup the instances and add to history
	/// </summary>
	/// <param name="instances"></param>
	public void UngroupInstances(Instance[] instances)
	{
		UngroupInstancesCommand command = new(Root.CreatorContext.Selections, instances);
		if (!command.IsEmpty) PushCommand(command);
	}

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

		Instance[] duplicates = Root.CreatorContext.Selections.DuplicateInstances(instances);
		CreateInstances(duplicates, Array.ConvertAll(duplicates, duplicate => duplicate.Parent!), "Duplicate instances");

		Root.CreatorContext.Gizmos.ResumeDrag();
	}

	public void DeleteInstances(Instance[] instances) =>
		PushCommand(new DeleteInstancesCommand(Root.CreatorContext.Selections, instances));

	public void CreateInstances(Instance[] instances, Instance parent) =>
		CreateInstances(instances, Array.ConvertAll(instances, _ => parent));

	public void CreateInstances(Instance[] instances, Instance[] parents, string title = "Create instances") =>
		PushCommand(new CreateInstancesCommand(Root.CreatorContext.Selections, instances, parents, title));

	public void ChangeTransforms(string title, (Dynamic Item, Transform3D Before, Transform3D After)[] changes) =>
		PushCommand(new TransformCommand(title, changes));

	public void ChangeValue<TTarget, TValue>(string title, TTarget[] targets, TValue[] oldValues, TValue newValue, Action<TTarget, TValue> set, Action<TValue>? onChanged = null) where TTarget : NetworkedObject =>
		PushCommand(new ChangeValueCommand<TTarget, TValue>(title, targets, oldValues, newValue, set, onChanged));

	public void RenameInstance(Instance instance, string newName) =>
		ChangeValue("Rename instance", new[] { instance }, new[] { instance.Name }, newName, (target, name) => target.Name = name);

	internal void ChangeUIField(string title, UIField target, UIFieldState before, UIFieldState after)
	{
		if (before != after) PushCommand(new UIFieldStateCommand(title, target, before, after));
	}

	public void MoveInstances((Instance Item, Instance? OldParent, int OldIndex, Instance NewParent, int NewIndex)[] moves) =>
		PushCommand(new ReparentInstancesCommand(Root.CreatorContext.Selections, moves));

	public enum GroupAsEnum
	{
		Model,
		Folder,
		RigidBody
	}
}
