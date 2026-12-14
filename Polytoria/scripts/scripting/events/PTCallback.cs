// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Attributes;
using Polytoria.Scripting.Luau;
using Polytoria.Shared;
using System;
using Script = Polytoria.Datamodel.Script;

namespace Polytoria.Scripting;

public class PTCallback(Action<object?[]> target) : IDisposable, IScriptObject
{
	public Delegate? OriginalDelegate = null!;
	internal Action<object>? SingleAction;
	public Action<object?[]> TargetAction = target;
	public IScriptLanguageProvider LangProvider = null!;
	public Script? FromScript;
	internal int SignalConnections;
	private bool _disposed = false;
	public bool Disposed => _disposed;

	public void Invoke(params object?[] args) => InvokeDirect(args);

	public void InvokeDirect(object?[] args)
	{
		if (_disposed) return;
		if (PT.IsMainThread() || !Globals.GDAvailable)
		{
			TargetAction.Invoke(args);
			return;
		}
		Schedule(args);
	}

	// Keep the captured arguments out of the main-thread dispatch path.
	private void Schedule(object?[] args) => PT.CallOnMainThread(() => TargetAction.Invoke(args));

	internal void InvokeOne(object? arg)
	{
		if (_disposed) return;

		if (PT.IsMainThread() || !Globals.GDAvailable)
		{
			if (SingleAction != null)
			{
				SingleAction(arg!);
				return;
			}

			TargetAction.Invoke([arg]);
			return;
		}

		Schedule([arg]);
	}

	[ScriptMetamethod(ScriptObjectMetamethod.Call), HandlesLuaState]
	public int LuaCall(LuaState state)
	{
		object?[] args = new object?[state.GetTop()];
		for (int i = 0; i < args.Length; i++)
		{
			args[i] = LuauProvider.Singleton.LuaToObject(state, i + 2, getAsFunction: true);
		}
		TargetAction.Invoke(args);

		return 0;
	}

	public void Dispose()
	{
		if (_disposed) return;
		_disposed = true;
		GC.SuppressFinalize(this);
	}
}
