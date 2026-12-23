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
	/// <summary>
	/// Callback that <see cref="PTSignal.Once(PTCallback)"/> wrapped with this one. This wrapper counts as one of its connections.
	/// </summary>
	internal PTCallback? WrappedCallback;
	internal LuauProvider.FunctionReference? LuauFunction;
	private bool _disposed = false;
	public bool Disposed => _disposed;

	public void Invoke(params object?[] args)
	{
		InvokeDirect(args);
	}

	public void InvokeDirect(object?[] args)
	{
		if (_disposed) return;
		if (PT.IsMainThread() || !Globals.GDAvailable)
		{
			TargetAction.Invoke(args);
			return;
		}
		InvokeDeferred(args);
	}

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

		InvokeDeferred([arg]);
	}

	// Kept apart so that calls on the main thread don't allocate the closure
	private void InvokeDeferred(object?[] args)
	{
		PT.CallOnMainThread(() => TargetAction.Invoke(args));
	}

	[ScriptMetamethod(ScriptObjectMetamethod.Call), HandlesLuaState]
	public int LuaCall(LuaState state)
	{
		TargetAction.Invoke(LuauProvider.GetCallArguments(state));

		return 0;
	}

	public void Dispose()
	{
		if (_disposed) return;
		_disposed = true;
		GC.SuppressFinalize(this);
	}
}
