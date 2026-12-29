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

	private List<PTSignalConnection>? _connections;

	private HashSet<PTSignalConnection>? _ptSet;

	private static readonly Dictionary<Script, List<PTSignal>> _subscribedScripts = [];

	internal bool HasConnections => _connections is { Count: > 0 };

	public void Invoke(params object?[]? args)
	{
		InvokeDirect(args ?? []);
	}

	public void InvokeDirect(object?[] args)
	{
		if (_connections == null) return;

		for (int i = _connections.Count - 1; i >= 0; i--)
		{
			PTSignalConnection con = _connections[i];
			if (con.IsInvalid)
			{
				_connections.RemoveAt(i);
				_ptSet?.Remove(con);
				continue;
			}

			object?[] conArgs = args;
			if (con.Args is { Length: > 0 } extraArgs) conArgs = [.. extraArgs, .. conArgs];

			try { con.Callback.InvokeDirect(conArgs); }
			catch (Exception ex) { GD.PushError($"PTCallback Length: {args.Length} : " + ex); }
		}
	}

	public void InvokeOne(object? arg)
	{
		if (_connections == null) return;

		for (int i = _connections.Count - 1; i >= 0; i--)
		{
			PTSignalConnection con = _connections[i];
			if (con.IsInvalid)
			{
				_connections.RemoveAt(i);
				_ptSet?.Remove(con);
				continue;
			}

			try
			{
				if (con.Args is { Length: > 0 } extraArgs)
				{
					con.Callback.InvokeDirect([.. extraArgs, arg]);
				}
				else
				{
					con.Callback.InvokeOne(arg);
				}
			}
			catch (Exception ex) { GD.PushError("PTCallback Length: 1 : " + ex); }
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

	private void TryRemoveThisSignalFromScript(Script s)
	{
		if (!_subscribedScripts.TryGetValue(s, out List<PTSignal>? signals)) return;
		if (_connections?.Any(connection => connection.Callback.FromScript == s) == true) return;

		signals.Remove(this);
		if (signals.Count == 0)
		{
			_subscribedScripts.Remove(s);
		}
	}

	[ScriptMethod]
	public PTSignalConnection Connect(PTCallback action, params object?[] extra)
	{
		PTSignalConnection sc = new(this, action, extra);

		_ptSet ??= [];
		if (!_ptSet.Add(sc)) return sc;
		(_connections ??= []).Add(sc);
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

		int paramCount = del.Method.GetParameters().Length;
		bool takesArray = paramCount == 1 && del.Method.GetParameters()[0].ParameterType == typeof(object[]);

		PTCallback cb = new(args => del.DynamicInvoke(takesArray ? [args] : args)) { OriginalDelegate = del };
		Connect(cb);
	}

	public void Connect<T>(Action<T> action)
	{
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
		if (_ptSet?.RemoveWhere(con => con.Callback == action) == 0) return;
		if ((action.SignalConnections -= _connections?.RemoveAll(con => con.Callback == action) ?? 0) <= 0)
			ScriptService.FreePTCallback(action);

		if (action.FromScript != null)
		{
			TryRemoveThisSignalFromScript(action.FromScript);
		}

		Unsubscribed?.Invoke();
	}

	[ScriptMethod]
	public void Disconnect(PTSignalConnection action)
	{
		if (_ptSet?.Remove(action) != true) return;
		int index = _connections?.LastIndexOf(action) ?? -1;
		if (index >= 0) _connections!.RemoveAt(index);
		if (--action.Callback.SignalConnections <= 0)
			ScriptService.FreePTCallback(action.Callback);

		if (action.Callback.FromScript != null)
		{
			TryRemoveThisSignalFromScript(action.Callback.FromScript);
		}

		Unsubscribed?.Invoke();
	}

	public void Disconnect(Action action)
	{
		var con = _connections?.FirstOrDefault(c => action.Equals(c.Callback.OriginalDelegate));
		if (con == null) return;
		Disconnect(con.Value);
	}

	public void Disconnect(Action<object?[]> action)
	{
		var con = _connections?.FirstOrDefault(c => action.Equals(c.Callback.OriginalDelegate));
		if (con == null) return;
		Disconnect(con.Value);
	}

	public void Disconnect(Delegate del)
	{
		if (del is Action a) { Disconnect(a); return; }
		if (del is Action<object?[]> aArgs) { Disconnect(aArgs); return; }

		var con = _connections?.FirstOrDefault(c => c.Callback.OriginalDelegate == del);
		if (con == null) return;
		Disconnect(con.Value);
	}

	public void Disconnect<T>(Action<T> action)
	{
		var con = _connections?.FirstOrDefault(c => action.Equals(c.Callback.OriginalDelegate));
		if (con == null) return;
		Disconnect(con.Value);
	}

	public void Disconnect<T1, T2>(Action<T1, T2> action)
	{
		var con = _connections?.FirstOrDefault(c => action.Equals(c.Callback.OriginalDelegate));
		if (con == null) return;
		Disconnect(con.Value);
	}

	public void Disconnect<T1, T2, T3>(Action<T1, T2, T3> action)
	{
		var con = _connections?.FirstOrDefault(c => action.Equals(c.Callback.OriginalDelegate));
		if (con == null) return;
		Disconnect(con.Value);
	}

	public void Disconnect<T1, T2, T3, T4>(Action<T1, T2, T3, T4> action)
	{
		var con = _connections?.FirstOrDefault(c => action.Equals(c.Callback.OriginalDelegate));
		if (con == null) return;
		Disconnect(con.Value);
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
		PTSignalConnection? con = null;
		PTCallback handler = new(args =>
		{
			if (con.HasValue)
			{
				Disconnect(con.Value);
			}
			action.InvokeDirect(args);
			con = null;
		})
		{ FromScript = action.FromScript };

		con = Connect(handler);
	}

	public void Once(Action<object> action)
	{
		PTSignalConnection? con = null!;
		PTCallback cb = new PTCallback(args =>
		{
			Disconnect(con.Value);
			action.Invoke(args?.Length > 0 ? args[0]! : null!);
		})
		{ OriginalDelegate = action };
		con = Connect(cb);
	}

	public void Once(Action action)
	{
		PTSignalConnection? con = null!;
		PTCallback cb = new PTCallback(_ =>
		{
			Disconnect(con.Value);
			action();
		})
		{
			OriginalDelegate = action
		};
		con = Connect(cb);
	}

	public void Once(Action<object?[]> action)
	{
		PTSignalConnection? con = null!;
		PTCallback cb = new PTCallback(args =>
		{
			Disconnect(con.Value);
			action.Invoke(args ?? []);
		})
		{ OriginalDelegate = action };
		con = Connect(cb);
	}

	public void Once(Delegate del)
	{
		if (del is Action<object> a) { Once(a); return; }
		if (del is Action<object?[]> a2) { Once(a2); return; }

		PTSignalConnection? con = null!;
		PTCallback cb = new PTCallback(args =>
		{
			Disconnect(con.Value);
			del.DynamicInvoke(args ?? []);
		})
		{ OriginalDelegate = del };
		con = Connect(cb);
	}

	public void Once<T>(Action<T> action)
	{
		PTSignalConnection? con = null!;
		PTCallback cb = new PTCallback(args =>
		{
			Disconnect(con.Value);
			action((T)args[0]!);
		})
		{
			OriginalDelegate = action
		};
		con = Connect(cb);
	}

	public void Once<T1, T2>(Action<T1, T2> action)
	{
		PTSignalConnection? con = null!;
		PTCallback cb = new PTCallback(args =>
		{
			Disconnect(con.Value);
			action((T1)args[0]!, (T2)args[1]!);
		})
		{
			OriginalDelegate = action
		};
		con = Connect(cb);
	}

	public void Once<T1, T2, T3>(Action<T1, T2, T3> action)
	{
		PTSignalConnection? con = null!;
		PTCallback cb = new PTCallback(args =>
		{
			Disconnect(con.Value);
			action((T1)args[0]!, (T2)args[1]!, (T3)args[2]!);
		})
		{
			OriginalDelegate = action
		};
		con = Connect(cb);
	}

	public void Once<T1, T2, T3, T4>(Action<T1, T2, T3, T4> action)
	{
		PTSignalConnection? con = null!;
		PTCallback cb = new PTCallback(args =>
		{
			Disconnect(con.Value);
			action((T1)args[0]!, (T2)args[1]!, (T3)args[2]!, (T4)args[3]!);
		})
		{
			OriginalDelegate = action
		};
		con = Connect(cb);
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
		if (freeCallbacks && _connections != null)
		{
			foreach (var con in _connections)
			{
				if (!con.IsInvalid && --con.Callback.SignalConnections <= 0)
				{
					ScriptService.FreePTCallback(con.Callback);
				}
			}
		}

		_connections = null;
		_ptSet = null;
	}

	/// <summary>
	/// Disconnect all callbacks related to the target script
	/// </summary>
	/// <param name="s"></param>
	public void DisconnectFromScript(Script s)
	{
		if (_connections == null) return;

		for (int i = _connections.Count - 1; i >= 0; i--)
		{
			PTSignalConnection con = _connections[i];
			if (con.IsInvalid || con.Callback.FromScript == s)
			{
				_connections.RemoveAt(i);
				_ptSet?.Remove(con);
				Unsubscribed?.Invoke();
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

public readonly record struct PTSignalConnection(PTSignal Signal, PTCallback Callback, object?[]? Args = null) : IScriptObject
{
	[ScriptMethod]
	public readonly void Disconnect()
	{
		Signal.Disconnect(this);
	}

	public bool IsInvalid => Callback.Disposed;
}

public class PTSignal<T1> : PTSignal { }
public class PTSignal<T1, T2> : PTSignal { }
public class PTSignal<T1, T2, T3> : PTSignal { }
public class PTSignal<T1, T2, T3, T4> : PTSignal { }
