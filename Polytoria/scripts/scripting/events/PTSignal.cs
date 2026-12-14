// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Datamodel.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Script = Polytoria.Datamodel.Script;

namespace Polytoria.Scripting;


[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)]
public class PTSignal : IScriptObject
{
	public event Action? Subscribed;
	public event Action? Unsubscribed;

	private List<PTCallback?>? _ptCallbacks;
	private int _dispatchDepth;
	private int _removed;

	private HashSet<PTCallback>? _ptSet;

	// One entry per (script, signal), including a count for independently disconnected listeners.
	private static readonly Dictionary<Script, Dictionary<PTSignal, int>> _subscribedScripts = new(ReferenceEqualityComparer.Instance);

	internal bool HasConnections => _ptCallbacks != null && _ptCallbacks.Count > _removed;

	public void Invoke(params object?[]? args)
	{
		InvokeDirect(args ?? []);
	}

	public void InvokeDirect(object?[] args) => Dispatch(args, null);

	public void InvokeOne(object? arg) => Dispatch(null, arg);

	private void Dispatch(object?[]? args, object? single)
	{
		if (_ptCallbacks is not { Count: > 0 } callbacks) return;
		if (callbacks.Count == 1)
		{
			InvokeCallback(callbacks[0], 0, args, single);
			return;
		}

		// A handler may remove another listener, connect a new one, or fire again.
		// Keep the initial indices stable until the outermost call returns.
		_dispatchDepth++;
		try
		{
			for (int i = callbacks.Count - 1; i >= 0; i--)
			{
				InvokeCallback(callbacks[i], i, args, single);
				if (_ptCallbacks != callbacks) break;
			}
		}
		finally
		{
			if (--_dispatchDepth == 0 && _removed != 0)
			{
				_ptCallbacks!.RemoveAll(static cb => cb == null);
				_removed = 0;
			}
		}
	}

	private void InvokeCallback(PTCallback? callback, int index, object?[]? args, object? single)
	{
		if (callback == null) return;
		if (callback.Disposed)
		{
			RemoveCallbackAt(index);
			return;
		}
		try
		{
			if (args == null) callback.InvokeOne(single);
			else callback.InvokeDirect(args);
		}
		catch (Exception ex) { GD.PushError($"PTCallback Length: {args?.Length ?? 1} : " + ex.ToString()); }
	}

	private void AddThisSignalToScript(Script s)
	{
		if (!_subscribedScripts.TryGetValue(s, out Dictionary<PTSignal, int>? signals))
		{
			signals = [];
			_subscribedScripts[s] = signals;
		}
		CollectionsMarshal.GetValueRefOrAddDefault(signals, this, out _)++;
	}

	private void RemoveCallbackAt(int index)
	{
		PTCallback? callback = _ptCallbacks![index];
		if (callback == null) return;
		if (_dispatchDepth == 0) _ptCallbacks.RemoveAt(index);
		else
		{
			_ptCallbacks[index] = null;
			_removed++;
		}
		_ptSet?.Remove(callback);
		if (callback.FromScript is Script script) RemoveThisSignalFromScript(script);
	}

	private void RemoveThisSignalFromScript(Script s)
	{
		if (!_subscribedScripts.TryGetValue(s, out Dictionary<PTSignal, int>? signals)) return;

		if (signals.TryGetValue(this, out int count) && count > 1)
			signals[this] = count - 1;
		else
			signals.Remove(this);
		if (signals.Count == 0) _subscribedScripts.Remove(s);
	}

	[ScriptMethod]
	public PTSignalConnection Connect(PTCallback action)
	{
		PTSignalConnection sc = new() { Callback = action, Signal = this };

		// Most instance signals have zero or one listener. Only index larger lists.
		_ptCallbacks ??= [];
		if (_ptSet == null && _ptCallbacks.Count - _removed >= 8)
		{
			_ptSet = new(_ptCallbacks.Count);
			foreach (var callback in _ptCallbacks)
				if (callback != null) _ptSet.Add(callback);
		}
		if (_ptSet != null ? !_ptSet.Add(action) : _ptCallbacks.Contains(action)) return sc;
		_ptCallbacks.Add(action);
		action.SignalConnections++;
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

		if (FindCallback(del) != null)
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
		if (FindCallback(action) != null)
		{
			GD.PushWarning("This delegate already exists");
			return;
		}

		PTCallback cb = new(args => action((T)args[0]!))
		{
			OriginalDelegate = action,
			SingleAction = arg => action((T)arg)
		};
		Connect(cb);
	}

	public void Connect<T1, T2>(Action<T1, T2> action)
	{
		if (FindCallback(action) != null)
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
		if (FindCallback(action) != null)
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
		if (FindCallback(action) != null)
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
		int index = _ptCallbacks?.LastIndexOf(action) ?? -1;
		if (index < 0) return;
		RemoveCallbackAt(index);
		if (--action.SignalConnections <= 0)
			ScriptService.FreePTCallback(action);

		Unsubscribed?.Invoke();
	}

	private PTCallback? FindCallback(Delegate action)
	{
		if (_ptCallbacks != null)
		{
			foreach (var callback in _ptCallbacks)
				if (callback?.OriginalDelegate == action) return callback;
		}
		return null;
	}

	public void Disconnect(Delegate del)
	{
		if (FindCallback(del) is { } callback) Disconnect(callback);
	}

	public void Disconnect(Action action) => Disconnect((Delegate)action);
	public void Disconnect(Action<object?[]> action) => Disconnect((Delegate)action);
	public void Disconnect<T>(Action<T> action) => Disconnect((Delegate)action);
	public void Disconnect<T1, T2>(Action<T1, T2> action) => Disconnect((Delegate)action);
	public void Disconnect<T1, T2, T3>(Action<T1, T2, T3> action) => Disconnect((Delegate)action);
	public void Disconnect<T1, T2, T3, T4>(Action<T1, T2, T3, T4> action) => Disconnect((Delegate)action);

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
		if (_ptCallbacks == null) return;

		// Visit only the scripts subscribed to this signal, even during bulk deletion.
		foreach (var cb in _ptCallbacks)
		{
			if (cb == null) continue;
			if (cb.FromScript != null) RemoveThisSignalFromScript(cb.FromScript);
			if (freeCallbacks && !cb.Disposed && --cb.SignalConnections <= 0)
				ScriptService.FreePTCallback(cb);
		}

		_ptCallbacks = null;
		_ptSet = null;
		_removed = 0;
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
			if (cb != null && (cb.Disposed || cb.FromScript == s))
			{
				RemoveCallbackAt(i);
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
		if (_subscribedScripts.Remove(s, out Dictionary<PTSignal, int>? signals))
		{
			foreach (PTSignal signal in signals.Keys)
			{
				signal.DisconnectFromScript(s);
			}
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
