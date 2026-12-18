// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;

namespace Polytoria.Datamodel.Creator;

/// <summary>
/// Fixed-size undo/redo history. Dropped commands are disposed.
/// </summary>
internal sealed class CommandBuffer(int capacity, Action<Exception>? onDisposeError = null)
{
	private readonly CommandBase?[] _slots = new CommandBase?[capacity];
	private int _oldest;
	private int _count;
	private int _cursor;

	public bool CanUndo => _cursor > 0;
	public bool CanRedo => _cursor < _count;

	public void Push(CommandBase command)
	{
		DropRedo();

		if (_count == capacity)
		{
			DisposeSlot(_oldest);
			_oldest = (_oldest + 1) % capacity;
			_count--;
			_cursor--;
		}

		_slots[SlotOf(_count)] = command;
		_count++;
		_cursor++;
	}

	public CommandBase? StepBack() => CanUndo ? _slots[SlotOf(--_cursor)] : null;

	public CommandBase? StepForward() => CanRedo ? _slots[SlotOf(_cursor++)] : null;

	public void DropRedo()
	{
		while (_count > _cursor)
		{
			_count--;
			DisposeSlot(SlotOf(_count));
		}
	}

	public void Clear()
	{
		while (_count > 0)
		{
			_count--;
			DisposeSlot(SlotOf(_count));
		}
		_cursor = 0;
		_oldest = 0;
	}

	private int SlotOf(int offset) => (_oldest + offset) % capacity;

	private void DisposeSlot(int slot)
	{
		CommandBase? command = _slots[slot];
		_slots[slot] = null;

		try
		{
			command?.Dispose();
		}
		catch (Exception ex)
		{
			onDisposeError?.Invoke(ex);
		}
	}

	public void Discard(CommandBase command)
	{
		for (int index = 0; index < _count; index++)
		{
			if (!ReferenceEquals(_slots[SlotOf(index)], command)) continue;

			DisposeSlot(SlotOf(index));
			for (int next = index; next < _count - 1; next++)
			{
				_slots[SlotOf(next)] = _slots[SlotOf(next + 1)];
			}
			_slots[SlotOf(_count - 1)] = null;

			_count--;
			if (index < _cursor) _cursor--;
			return;
		}
	}
}
