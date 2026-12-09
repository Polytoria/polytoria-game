// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Datamodel.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Script = Polytoria.Datamodel.Script;

namespace Polytoria.Scripting;


[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)]
public class PTSignal : IScriptObject
{
	public event Action? Subscribed;
	public event Action? Unsubscribed;

	private List<PTCallback>? _ptCallbacks;

	private HashSet<PTCallback>? _ptSet;

	private readonly Dictionary<PTCallback, object?[]> _appendedArgs = [];

	private static readonly Dictionary<Script, List<PTSignal>> _subscribedScripts = [];

	internal bool HasConnections => _ptCallbacks is { Count: > 0 };

	public void Invoke(params object?[]? args)
	{
		InvokeDirect(args ?? []);
	}

	public void InvokeDirect(object?[] args)
	{
		if (_ptCallbacks == null) return;

		for (int i = _ptCallbacks.Count - 1; i >= 0; i--)
		{
			PTCallback? cb = _ptCallbacks[i];
			if (cb is null || cb.Disposed)
			{
				_ptCallbacks.RemoveAt(i);
				if (cb is not null) _ptSet?.Remove(cb);
				continue;
			}

			object?[] cbargs = args;
			if (_appendedArgs.TryGetValue(cb, out object?[] extraArgs))
			{
				if (extraArgs is { Length: > 0 }) cbargs = [.. extraArgs, .. cbargs];
			}

			try { cb.InvokeDirect(cbargs); }
			catch (Exception ex) { GD.PushError($"PTCallback Length: {args.Length} : " + ex.ToString()); }
		}
	}

	public void InvokeOne(object? arg)
	{
		if (_ptCallbacks == null) return;

		for (int i = _ptCallbacks.Count - 1; i >= 0; i--)
		{
			PTCallback? cb = _ptCallbacks[i];
			if (cb is null || cb.Disposed)
			{
				_ptCallbacks.RemoveAt(i);
				if (cb is not null) _ptSet?.Remove(cb);
				continue;
			}

			try
			{
				if (_appendedArgs.TryGetValue(cb, out object?[] extraArgs) && extraArgs is { Length: > 0 })
				{
					cb.InvokeDirect([.. extraArgs, arg]);
				}
				else
				{
					cb.InvokeOne(arg);
				}
			}
			catch (Exception ex) { GD.PushError("PTCallback Length: 1 : " + ex.ToString()); }
		}
	}

	private static List<PTSignal> GetSignalListFromScript(Script s)
	{
		if (!_subscribedScripts.TryGetValue(s, out List<PTSignal>? signals))
		{
			signals = [];
			_subscribedScripts[s] = signals;
		}
		return signals;
	}

	private void AddThisSignalToScript(Script s)
	{
		List<PTSignal> signals = GetSignalListFromScript(s);
		if (!signals.Contains(this))
		{
			signals.Add(this);
		}
	}

	private void RemoveThisSignalFromScript(Script s)
	{
		if (!_subscribedScripts.TryGetValue(s, out List<PTSignal>? signals)) return;
		if (_ptCallbacks?.Any(callback => callback.FromScript == s) == true) return;

		signals.Remove(this);
		if (signals.Count == 0)
		{
			_subscribedScripts.Remove(s);
		}
	}

	[ScriptMethod]
	public PTSignalConnection Connect(PTCallback action, params object?[] extra)
	{
		PTSignalConnection sc = new() { Callback = action, Signal = this };

		_ptSet ??= [];
		if (!_ptSet.Add(action)) return sc;
		(_ptCallbacks ??= []).Add(action);
		action.SignalConnections++;
		_appendedArgs.Add(action, extra);
		if (action.FromScript != null)
		{
			AddThisSignalToScript(action.FromScript);
		}
		Subscribed?.Invoke();

		return sc;
	}

	public void Connect(Action action)
	{
		PTCallback cb = new(_ => action()) { OriginalDelegate = action, SingleAction = _ => action() };
		Connect(cb);
	}

	public void Connect(Action<object> action)
	{
		PTCallback cb = new(args => action(args?.Length > 0 ? args[0]! : null!)) { OriginalDelegate = action, SingleAction = action };
		Connect(cb);
	}

	public void Connect(Delegate del)
	{
		if (del is Action a) { Connect(a); return; }
		if (del is Action<object?[]> aArgs) { Connect(aArgs); return; }

		if (_ptCallbacks?.Any(c => c.OriginalDelegate == del) == true)
		{
			GD.PushWarning("This delegate already exists");
			return;
		}

		int paramCount = del.Method.GetParameters().Length;
		bool takesArray = paramCount == 1 && del.Method.GetParameters()[0].ParameterType == typeof(object[]);

		PTCallback cb = new(args => del.DynamicInvoke(takesArray ? [args] : args)) { OriginalDelegate = del };
		Connect(cb);
	}

	public void Connect<T>(Action<T> action)
	{
		if (_ptCallbacks?.Any(c => c.OriginalDelegate?.Equals(action) == true) == true)
		{
			GD.PushWarning("This delegate already exists");
			return;
		}

		PTCallback cb = new(args =>
		{
			action((T)args[0]!);
		})
		{
			OriginalDelegate = action
		};
		Connect(cb);
	}

	public void Connect<T1, T2>(Action<T1, T2> action)
	{
		if (_ptCallbacks?.Any(c => c.OriginalDelegate?.Equals(action) == true) == true)
		{
			GD.PushWarning("This delegate already exists");
			return;
		}

		PTCallback cb = new(args =>
		{
			action((T1)args[0]!, (T2)args[1]!);
		})
		{
			OriginalDelegate = action
		};
		Connect(cb);
	}

	public void Connect<T1, T2, T3>(Action<T1, T2, T3> action)
	{
		if (_ptCallbacks?.Any(c => c.OriginalDelegate?.Equals(action) == true) == true)
		{
			GD.PushWarning("This delegate already exists");
			return;
		}

		PTCallback cb = new(args =>
		{
			action((T1)args[0]!, (T2)args[1]!, (T3)args[2]!);
		})
		{
			OriginalDelegate = action
		};
		Connect(cb);
	}

	public void Connect<T1, T2, T3, T4>(Action<T1, T2, T3, T4> action)
	{
		if (_ptCallbacks?.Any(c => c.OriginalDelegate?.Equals(action) == true) == true)
		{
			GD.PushWarning("This delegate already exists");
			return;
		}

		PTCallback cb = new(args =>
		{
			action((T1)args[0]!, (T2)args[1]!, (T3)args[2]!, (T4)args[3]!);
		})
		{
			OriginalDelegate = action
		};
		Connect(cb);
	}

	[ScriptMethod]
	public void Disconnect(PTCallback action)
	{
		if (_ptSet?.Remove(action) != true) return;
		int index = _ptCallbacks?.LastIndexOf(action) ?? -1;
		if (index >= 0) _ptCallbacks!.RemoveAt(index);
		if (--action.SignalConnections <= 0)
			ScriptService.FreePTCallback(action);

		if (action.FromScript != null)
		{
			RemoveThisSignalFromScript(action.FromScript);
		}

		Unsubscribed?.Invoke();
	}

	public void Disconnect(Action action)
	{
		var cb = _ptCallbacks?.FirstOrDefault(c => c.OriginalDelegate?.Equals(action) == true);
		if (cb == null) return;
		Disconnect(cb);
	}

	public void Disconnect(Action<object?[]> action)
	{
		var cb = _ptCallbacks?.FirstOrDefault(c => c.OriginalDelegate?.Equals(action) == true);
		if (cb == null) return;
		Disconnect(cb);
	}

	public void Disconnect(Delegate del)
	{
		if (del is Action a) { Disconnect(a); return; }
		if (del is Action<object?[]> aArgs) { Disconnect(aArgs); return; }

		var cb = _ptCallbacks?.FirstOrDefault(c => c.OriginalDelegate == del);
		if (cb == null) return;
		Disconnect(cb);
	}

	public void Disconnect<T>(Action<T> action)
	{
		var cb = _ptCallbacks?.FirstOrDefault(c => c.OriginalDelegate?.Equals(action) == true);
		if (cb == null) return;
		Disconnect(cb);
	}

	public void Disconnect<T1, T2>(Action<T1, T2> action)
	{
		var cb = _ptCallbacks?.FirstOrDefault(c => c.OriginalDelegate?.Equals(action) == true);
		if (cb == null) return;
		Disconnect(cb);
	}

	public void Disconnect<T1, T2, T3>(Action<T1, T2, T3> action)
	{
		var cb = _ptCallbacks?.FirstOrDefault(c => c.OriginalDelegate?.Equals(action) == true);
		if (cb == null) return;
		Disconnect(cb);
	}

	public void Disconnect<T1, T2, T3, T4>(Action<T1, T2, T3, T4> action)
	{
		var cb = _ptCallbacks?.FirstOrDefault(c => c.OriginalDelegate?.Equals(action) == true);
		if (cb == null) return;
		Disconnect(cb);
	}

	[ScriptMetamethod(ScriptObjectMetamethod.ToString)]
	public static string ToString(PTSignal? _)
	{
		return "<PTSignal>";
	}

	[ScriptMethod]
	public async Task<object?[]> Wait([ScriptingCaller] Script? caller = null)
	{
		TaskCompletionSource<object?[]> tcs = new();
		PTCallback? callback = null;
		callback = new(args =>
		{
			if (callback != null)
				Disconnect(callback);
			tcs.TrySetResult(args ?? []);
		})
		{
			FromScript = caller
		};
		Connect(callback);

		CancellationToken cancellationToken = caller?.LuauCancellation?.Token ?? CancellationToken.None;
		using CancellationTokenRegistration registration = cancellationToken.Register(
			static state => ((TaskCompletionSource<object?[]>)state!).TrySetCanceled(), tcs);
		return await tcs.Task;
	}

	[ScriptMethod]
	public void Once(PTCallback action)
	{
		PTCallback? handler = null;
		handler = new(args =>
		{
			if (handler != null)
			{
				Disconnect(handler);
			}
			action.InvokeDirect(args);
			handler = null;
		})
		{ FromScript = action.FromScript };

		Connect(handler);
	}

	public void Once(Action<object> action)
	{
		PTCallback? cb = null;
		cb = new PTCallback(args =>
		{
			Disconnect(cb!);
			action.Invoke(args?.Length > 0 ? args[0]! : null!);
		})
		{ OriginalDelegate = action };
		Connect(cb);
	}

	public void Once(Action action)
	{
		PTCallback? cb = null;

		cb = new PTCallback(_ =>
		{
			Disconnect(cb!);
			action();
		})
		{
			OriginalDelegate = action
		};

		Connect(cb);
	}

	public void Once(Action<object?[]> action)
	{
		PTCallback? cb = null;
		cb = new PTCallback(args =>
		{
			Disconnect(cb!);
			action.Invoke(args ?? []);
		})
		{ OriginalDelegate = action };
		Connect(cb);
	}

	public void Once(Delegate del)
	{
		if (del is Action<object> a) { Once(a); return; }
		if (del is Action<object?[]> a2) { Once(a2); return; }

		PTCallback? cb = null;
		cb = new PTCallback(args =>
		{
			Disconnect(cb!);
			del.DynamicInvoke(args ?? []);
		})
		{ OriginalDelegate = del };
		Connect(cb);
	}

	public void Once<T>(Action<T> action)
	{
		PTCallback? cb = null;
		cb = new PTCallback(args =>
		{
			Disconnect(cb!);
			action((T)args[0]!);
		})
		{
			OriginalDelegate = action
		};

		Connect(cb);
	}

	public void Once<T1, T2>(Action<T1, T2> action)
	{
		PTCallback? cb = null;
		cb = new PTCallback(args =>
		{
			Disconnect(cb!);
			action((T1)args[0]!, (T2)args[1]!);
		})
		{
			OriginalDelegate = action
		};

		Connect(cb);
	}

	public void Once<T1, T2, T3>(Action<T1, T2, T3> action)
	{
		PTCallback? cb = null;
		cb = new PTCallback(args =>
		{
			Disconnect(cb!);
			action((T1)args[0]!, (T2)args[1]!, (T3)args[2]!);
		})
		{
			OriginalDelegate = action
		};

		Connect(cb);
	}

	public void Once<T1, T2, T3, T4>(Action<T1, T2, T3, T4> action)
	{
		PTCallback? cb = null;
		cb = new PTCallback(args =>
		{
			Disconnect(cb!);
			action((T1)args[0]!, (T2)args[1]!, (T3)args[2]!, (T4)args[3]!);
		})
		{
			OriginalDelegate = action
		};

		Connect(cb);
	}

	public void DisconnectAll(bool freeCallbacks = true)
	{
		List<Script> keys = [.. _subscribedScripts.Keys];
		foreach (var key in keys)
		{
			if (_subscribedScripts.TryGetValue(key, out var list))
			{
				list.Remove(this);
				if (list.Count == 0)
				{
					_subscribedScripts.Remove(key);
				}
			}
		}

		// Free all Lua callbacks
		if (freeCallbacks && _ptCallbacks != null)
		{
			foreach (var cb in _ptCallbacks)
			{
				if (cb != null && !cb.Disposed && --cb.SignalConnections <= 0)
				{
					ScriptService.FreePTCallback(cb);
				}
			}
		}

		_ptCallbacks = null;
		_ptSet = null;
	}

	/// <summary>
	/// Disconnect all callbacks related to the target script
	/// </summary>
	/// <param name="s"></param>
	public void DisconnectFromScript(Script s)
	{
		if (_ptCallbacks == null) return;

		for (int i = _ptCallbacks.Count - 1; i >= 0; i--)
		{
			PTCallback? cb = _ptCallbacks[i];
			if (cb is null || cb.Disposed || cb.FromScript == s)
			{
				_ptCallbacks.RemoveAt(i);
				if (cb is not null) _ptSet?.Remove(cb);
				Unsubscribed?.Invoke();
				continue;
			}
		}
	}

	/// <summary>
	/// Cleanup all PTSignals from target script
	/// </summary>
	/// <param name="s"></param>
	public static void CleanupScript(Script s)
	{
		if (_subscribedScripts.TryGetValue(s, out List<PTSignal>? signals))
		{
			foreach (PTSignal signal in signals.ToArray())
			{
				signal.DisconnectFromScript(s);
			}
			_subscribedScripts.Remove(s);
		}
	}
}

public struct PTSignalConnection() : IScriptObject
{
	internal PTSignal Signal = null!;
	internal PTCallback Callback = null!;

	[ScriptMethod]
	public readonly void Disconnect()
	{
		Signal.Disconnect(Callback);
	}
}

public class PTSignal<T1> : PTSignal { }
public class PTSignal<T1, T2> : PTSignal { }
public class PTSignal<T1, T2, T3> : PTSignal { }
public class PTSignal<T1, T2, T3, T4> : PTSignal { }
