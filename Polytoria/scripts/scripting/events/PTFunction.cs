// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Attributes;
using Polytoria.Scripting.Luau;
using Polytoria.Shared;
using System;
using System.Threading;
using System.Threading.Tasks;
using Script = Polytoria.Datamodel.Script;

namespace Polytoria.Scripting;

public class PTFunction(Func<object?[], Task<object?[]>> target) : IScriptObject
{
	public Func<object?[], Task<object?[]>> _targetAction = target;
	public IScriptLanguageProvider LangProvider = null!;
	internal Script? FromScript;

	public async Task<object?[]> Call(params object?[]? args)
	{
		return await CallDirect(args ?? []);
	}

	public async Task<object?[]> CallDirect(object?[]? args)
	{
		return await _targetAction.Invoke(args ?? []);
	}

	/// <summary>
	/// Call the function for the engine. Errors are logged for the script and return null.
	/// </summary>
	internal async Task<object?[]?> TryCall(params object?[] args)
	{
		try
		{
			return await CallDirect(args);
		}
		catch (Exception ex)
		{
			if (FromScript is { IsDeleted: false })
				FromScript.Root.ScriptService.Logger.LogError(FromScript, $"[{FromScript.LuaPath}] {ex.Message}");
			else
				PT.PrintErr(ex);
			return null;
		}
	}

	[ScriptMetamethod(ScriptObjectMetamethod.Call), HandlesLuaState]
	public int LuaCall(LuaState state)
	{
		Script script = LuauProvider.GetScriptInstance(state);
		object?[] args = LuauProvider.GetCallArguments(state);
		TaskCompletionSource<int> tcs = new();
		LuauProvider.SetYieldTask(state, tcs.Task);

		_ = HandleCallAsync(state, args, tcs, script);

		return state.Yield(1);
	}

	private async Task HandleCallAsync(LuaState state, object?[] args, TaskCompletionSource<int> tcs, Script script)
	{
		try
		{
			LuauProvider provider = (LuauProvider)script.LanguageProvider;
			CancellationToken stopToken = script.LuauStopToken;
			object?[] results = await Call(args ?? []).WaitAsync(stopToken);
			if (!script.ShouldContinue)
			{
				tcs.TrySetResult(0);
				return;
			}
			foreach (object? item in results)
			{
				provider.PushValueToLua(state, item);
			}
			tcs.TrySetResult(results.Length);
		}
		catch (Exception ex)
		{
			tcs.TrySetException(ex);
		}
	}
}
