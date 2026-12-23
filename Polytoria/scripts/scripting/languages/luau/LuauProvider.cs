// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Datamodel;
using Polytoria.Datamodel.Resources;
using Polytoria.Datamodel.Services;
#if DEBUG
using Polytoria.DatamodelTest;
#endif
using Polytoria.Enums;
using Polytoria.Scripting.Datatypes;
using Polytoria.Scripting.Extensions;
using Polytoria.Scripting.Libraries;
using Polytoria.Shared;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Runtime.CompilerServices;
using System.Threading;
using Script = Polytoria.Datamodel.Script;
using System.Diagnostics;

namespace Polytoria.Scripting.Luau;

public sealed partial class LuauProvider : IScriptLanguageProvider
{
	private const DynamicallyAccessedMemberTypes DynamicallyAccessedTypes = DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicMethods;
	private const int GCStepThreshold = 100;
	private const int GCStepSize = 100;
	private const int Vector2Tag = 2;
	private const int ColorTag = 3;
	private const int QuaternionTag = 4;
	private const int BoundsTag = 5;

	// Tables with a larger index and only few entries are converted to a dictionary instead of an array
	private const int MaxSparseArrayLength = 1 << 24;

	// A module with an endless loop at its top level never returns, scripts that require it have to go on at some point
	private static readonly TimeSpan _moduleLoadTimeout = TimeSpan.FromSeconds(10);

	private static readonly Dictionary<IntPtr, FunctionReference> _ptrToCallback = [];

	private static readonly ConditionalWeakTable<object, object> _objectIDS = new();
	private static int _nextObjectID;

	private static IntPtr _lastScriptGlobals;
	private static Script? _lastScript;

	private readonly Dictionary<Type, int> _metatableRefs = [];
	private readonly bool[] _inlineMetatables = new bool[BoundsTag + 1];
	private readonly Dictionary<Type, int> _enumMetatableRefs = [];
	private int _weakCacheRef;
	private int? _environmentRef;
	private int? _compatibilityEnvironmentRef;

	private int _allocsSinceLastGC;
	private int _releasedThreadsSinceLastGC;
	private int _lastFunctionSweepCollection;
	private readonly HashSet<Script> _activeScripts = [];
	private bool _disposed;

	internal LuaState GlobalLuaState = null!;

	private static readonly IntPtr _internalScriptPtr = 0x61;
	private static readonly IntPtr _loggerPtr = 0x67;

	/// <summary>
	/// Data of threads that called an async function since a script last resumed them and don't wait for one right now.
	/// </summary>
	private static readonly IntPtr _calledAsyncMarker = 1;

	public static readonly Dictionary<string, Type> LuaLibraries = new()
	{
		{ "json", typeof(LuaLibJSON) },
		{ "guid", typeof(LuaLibGUID) },
	};

	public static readonly Dictionary<string, Type> LuaExtensions = new()
	{
		{ "math", typeof(LuaExtensionMath) },
	};

	public static readonly Dictionary<string, Type> EnumMapCompatibility = new()
	{
		{ "CameraMode", typeof(Camera.LegacyCameraModeEnum) },
		{ "CollisionType", typeof(Datamodel.Mesh.CollisionTypeEnum) },
		{ "TextFontPreset", typeof(BuiltInFontAsset.BuiltInTextFontPresetEnum) },
		{ "TextJustify", typeof(TextVerticalAlignmentEnum) },
		{ "TweenType", typeof(LeanTweenType) },
		{ "KeyCode", typeof(LegacyKeyCode) },
		{ "PartShape", typeof(Part.LegacyShapeEnum) },
	};

	public static readonly string[] DisallowedGlobals =
	[
		"load",
		"loadfile",
		"loadstring",
		"dofile",
		"package",
		"io",
		"setfenv",
		"getfenv",
		"jit",
		"ffi",
		"module",
		"thread",
		"newproxy",
	];

	private static readonly HashSet<string> _mutableGlobalNames =
	[
		"game",
		"world",
		"script",
		"Environment",
		"Lighting",
		"Players",
		"ScriptService",
		"Hidden",
		"ServerHidden",
		"PlayerDefaults",
		"PlayerGUI",
		"Chat",
		"Filter",
		"Camera",
		"Assets",
		"Input",
		"Achievements",
		"Tween",
		"CoreUI",
		"Stats",
		"Teams",
		"Datastore",
		"Http",
		"Insert",
		"Purchases",
		"Capture",
		"Presence",
		"Preferences",
		"Worlds",
		"Hooks",
		"Creator",
		"IO",
		"Context",
		"Addons",
		"Selections",
		"History",
		"CreatorGUI",
		.. ScriptService.GlobalDataMap.Keys.Where(name => name != "Vector3"),
	];

	private static readonly IntPtr _mutableGlobals = AllocStringArray([.. _mutableGlobalNames]);

	public LuauProvider()
	{
		LuaState state = new();
		GlobalLuaState = state;
		state.InstallCallbacks(ScriptInterfaceInvokers.MemberNames());
		_weakCacheRef = InitializeCache(state);
		state.OpenLibs();

		foreach (string item in DisallowedGlobals)
		{
			state.PushNil();
			state.SetGlobal(item);
		}

		// Register custom coroutine.resume
		state.GetGlobal("coroutine");
		state.PushCFunction(LuaCoroutineResume, "coroutine.resume");
		state.SetField(-2, "resume");

		state.PushCFunction(LuaCoroutineWrap, "coroutine.wrap");
		state.SetField(-2, "wrap");

		state.PushCFunction(LuaCoroutineRunning, "coroutine.running");
		state.SetField(-2, "running");

		RegisterLuaExtensions(state);

		state.PushVector(Vector3.Zero);
		ApplyMetatable(state, typeof(PTVector3));
		state.Pop(1);

		// Set all global library tables to read-only
		state.PushNil();
		while (state.Next(LuaState.LUA_GLOBALSINDEX))
		{
			if (state.IsTable(-1))
				state.SetReadOnly(-1, true);
			state.Pop(1);
		}

		// Set all builtin metatables to read-only
		state.PushString("");
		if (state.GetMetaTable(-1) != LuaType.Nil)
		{
			state.SetReadOnly(-1, true);
			state.Pop(2); // pop metatable + string
		}
		else
		{
			state.Pop(1); // pop string
		}
	}

	public void Run(Script script)
	{
		LuaState state;
		try
		{
			state = InitializeScript(script);
		}
		catch (Exception e)
		{
			script.Root.ScriptService.Logger.LogError(script, e.Message);
			Close(script);
			return;
		}

		// Try compile
		try
		{
			script.TryCompile();
		}
		catch (Exception e)
		{
			script.Root.ScriptService.Logger.LogError(script, e.Message);
			Close(script);
			return;
		}

		// Load & Run
		try
		{
			state.Load(script.LuaPath, script.Bytecode!);

			async void run()
			{
				await ResumeThread(state, null, 0, isMainThread: true, threadIsRooted: true);
			}

			run();
		}
		catch (Exception e)
		{
			script.Root.ScriptService.Logger.LogError(script, e.Message);
			Close(script);
		}
	}

	public byte[] CompileSource(string source)
	{
		return LuaState.Compile(source, _mutableGlobals);
	}

	private static unsafe IntPtr AllocStringArray(string[] strings)
	{
		IntPtr* array = (IntPtr*)NativeMemory.AllocZeroed((nuint)(strings.Length + 1), (nuint)IntPtr.Size);
		for (int i = 0; i < strings.Length; i++)
			array[i] = Marshal.StringToCoTaskMemUTF8(strings[i]);
		return (IntPtr)array;
	}

	public LuaState InitializeScript(Script script)
	{
		LuaState state = NewThread(GlobalLuaState);
		script.LuauStateRef = GlobalLuaState.Ref();
		script.LuauState = state;
		script.LanguageProvider = this;
		script.LuauActive = true;
		script.LuauCancellation?.Dispose();
		script.LuauCancellation = new();
		_activeScripts.Add(script);

		PushEnvironment(state, script.Compatibility);
		state.Replace(LuaState.LUA_GLOBALSINDEX);
		state.SetSafeEnv(LuaState.LUA_GLOBALSINDEX, 1);

		// Internal script
		SetGlobalTablePtr(state, _internalScriptPtr, script);
		SetGlobalTablePtr(state, _loggerPtr, script.Root.ScriptService.Logger);

		// Randomize on start
		GD.Randomize();
		state.GetGlobal("math");
		state.GetField(-1, "randomseed");
		state.PushInteger((long)(GD.Randf() * 100000));
		state.Call(1, 0);
		state.Pop(1);

		Dictionary<string, IScriptObject?> staticObjects = ScriptService.GetStaticObjects(script.Root, script);

		foreach ((string key, IScriptObject? instance) in staticObjects)
		{
#if DEBUG
			if (!_mutableGlobalNames.Contains(key))
				PT.PrintErr($"{key} is missing from _mutableGlobalNames");
#endif
			PushValueToLua(state, instance);
			state.SetGlobal(key);
		}

		PushValueToLua(state, script);
		state.SetGlobal("script");

		PushValueToLua(state, script.Root);
		state.SetGlobal("game");

		PushValueToLua(state, script.Root);
		state.SetGlobal("world");

		state.PushBoolean(script.Root.WorldID == 0);
		state.SetGlobal("_LOCALTEST");

		var mainThread = NewThread(state);
		script.LuauMainThreadRef = state.Ref();
		script.LuauMainThread = mainThread;

		return mainThread;
	}

	/// <summary>
	/// Push a new globals table with everything that does not depend on the script.
	/// </summary>
	private void PushEnvironment(LuaState state, bool compatibility)
	{
		ref int? environmentRef = ref compatibility ? ref _compatibilityEnvironmentRef : ref _environmentRef;
		environmentRef ??= CreateEnvironment(compatibility);

		state.GetRef(environmentRef.Value);
		state.CloneTable(-1);
		state.Remove(-2);

		// Scripts can write to the enum tables, so each one needs its own copies
		if (compatibility)
		{
			CloneInnerTables(state);
		}
		else
		{
			state.GetField(-1, "Enums");
			state.CloneTable(-1);
			CloneInnerTables(state);
			state.SetField(-3, "Enums");
			state.Pop(1);
		}
	}

	private static void CloneInnerTables(LuaState state)
	{
		state.PushNil();
		while (state.Next(-2))
		{
			if (state.IsTable(-1))
			{
				state.PushValue(-2);
				state.CloneTable(-2);
				state.RawSet(-5);
			}
			state.Pop(1);
		}
	}

	private int CreateEnvironment(bool compatibility)
	{
		LuaState state = NewThread(GlobalLuaState);
		state.SandboxGlobals();

		state.Register("print", LuaPrint);
		state.Register("warn", LuaWarn);
		state.Register("wait", LuaWait);
		state.Register("spawn", LuaSpawn);
		state.Register("tick", LuaTick);
		state.Register("time", LuaTime);
		state.Register("require", LuaRequire);
		state.Register("pcall", LuaPCall);

#if DEBUG
		// Test special function
		if (DatamodelTestEntry.IsTesting)
		{
			state.Register("quit", LuaDMTestQuit);
		}
#endif

		foreach ((string name, Type lib) in LuaLibraries)
		{
			PushCSClass(state, lib);
			state.SetGlobal(name);
		}

		foreach ((string name, Type lib) in ScriptService.GlobalDataMap)
		{
			PushCSClass(state, lib);
			state.SetGlobal(name);
		}

		state.PushString(Globals.AppVersion);
		state.SetGlobal("_POLY_VERSION");

		state.PushBoolean(true);
		state.SetGlobal("_POLY_2");

		// Expose all instantiatables
		foreach ((string name, Type type) in TypeRegistry.InstantiableTypes)
		{
#pragma warning disable IL2072 // Datamodel types has the reflections
			PushCSClass(state, type);
#pragma warning restore IL2072 // Target parameter argument does not satisfy 'DynamicallyAccessedMembersAttribute' in call to target method. The return value of the source method does not have matching annotations.
			state.SetGlobal(name);
		}

		PushCSClass(state, typeof(Instance));
		state.SetGlobal("Instance");

		if (!compatibility)
		{
			state.NewTable();
		}

		foreach ((string name, Type e) in ScriptService.EnumMap)
		{
			PushEnumTable(state, e);
			if (compatibility)
			{
				state.SetGlobal(name);
			}
			else
			{
				state.SetField(-2, name);
			}
		}

		if (!compatibility)
		{
			state.SetGlobal("Enums");
		}

		// Extra enum compatibility map
		if (compatibility)
		{
			foreach ((string name, Type e) in EnumMapCompatibility)
			{
				PushEnumTable(state, e);
				state.SetGlobal(name);
			}
		}

		state.PushValue(LuaState.LUA_GLOBALSINDEX);
		int environmentRef = state.Ref();
		GlobalLuaState.Pop(1);
		return environmentRef;
	}

	public async Task CallAsync(Script script, string funcName, object?[]? args)
	{
		if (script.LuauMainThread == null || !script.LuauMainThread.IsAlive)
		{
			throw new Exception("Target script is not active");
		}

		LuaState mainThread = script.LuauMainThread;
		if (RentGlobalFunction(script, mainThread, funcName) is not (LuaState co, int coRef))
			return;

		int narg = args?.Length ?? 0;
		co.CheckStack(narg);
		for (int i = 0; i < narg; i++)
			PushValueToLua(co, args![i]);

		await RunRentedThread(script, co, coRef, mainThread, narg);
	}

	private static (LuaState Thread, int Ref)? RentGlobalFunction(Script script, LuaState mainThread, string name)
	{
		lock (mainThread)
		{
			mainThread.GetGlobal(name);
			if (!mainThread.IsFunction(-1))
			{
				mainThread.Pop(1);
				return null;
			}

			(LuaState co, int coRef) = RentThread(script, mainThread);
			mainThread.XMove(co, 1);
			return (co, coRef);
		}
	}

	public void Close(Script script)
	{
		if (script.LuauState == null) return;
		LuaState state = script.LuauState;
		script.LuauActive = false;
		script.Ran = false;
		script.LuauCancellation?.Cancel();
		script.LuauCancellation?.Dispose();
		script.LuauCancellation = null;

		ReleaseThreadReferences(script);
		script.LuauIdleThreads.Clear();
		script.LuauRentedThreads.Clear();
		script.LuauUpdateTask = null;
		script.LuauFixedUpdateTask = null;

		foreach (FunctionReference function in script.LuauFunctionReferences)
		{
			ReleaseFunctionReference(function);
			if (function.Owner.TryGetTarget(out object? owner) && owner is PTCallback callback)
				callback.Dispose();
		}
		script.LuauFunctionReferences.Clear();

		PTSignal.CleanupScript(script);

		if (_lastScript == script)
		{
			_lastScript = null;
			_lastScriptGlobals = IntPtr.Zero;
		}

		if (script is ModuleScript module)
		{
			if (module.CachedLuauResultRef.HasValue)
			{
				state.Unref(module.CachedLuauResultRef.Value);
				module.CachedLuauResultRef = null;
			}

			module.LuauLoading = null;
			module.LuauLoadError = null;
			module.LuauWaitingFor.Clear();
		}

		if (script.LuauMainThreadRef.HasValue)
			state.Unref(script.LuauMainThreadRef.Value);
		if (script.LuauStateRef.HasValue)
			GlobalLuaState.Unref(script.LuauStateRef.Value);

		script.LuauMainThread?.Dispose();
		state.Dispose();
		script.LuauMainThread = null;
		script.LuauState = null;
		script.LuauMainThreadRef = null;
		script.LuauStateRef = null;
		_activeScripts.Remove(script);

	}

	public void CallUpdate(Script script, double delta)
	{
		if (script.LuauUpdateTask is { IsCompleted: false }) return;
		script.LuauUpdateTask = CallDeltaFunction(script, script.Compatibility ? "_update" : "_Update", delta);
	}

	public void CallFixedUpdate(Script script, double delta)
	{
		if (script.LuauFixedUpdateTask is { IsCompleted: false }) return;
		script.LuauFixedUpdateTask = CallDeltaFunction(script, script.Compatibility ? "_fixed_update" : "_FixedUpdate", delta);
	}

	private static Task? CallDeltaFunction(Script script, string name, double delta)
	{
		if (script.LuauMainThread is not { IsAlive: true } mainThread) return null;
		if (RentGlobalFunction(script, mainThread, name) is not (LuaState co, int coRef)) return null;

		co.PushNumber(delta);
		return RunRentedThread(script, co, coRef, mainThread, 1);
	}

	private void RegisterLuaExtensions(LuaState state)
	{
		Script s = GetScriptInstance(state);
		foreach ((string libName, Type type) in LuaExtensions)
		{
			state.GetGlobal(libName);
			try
			{
				MethodInfo[] methods = type.GetMethods();

				foreach (MethodInfo method in methods)
				{
					ScriptMethodAttribute? attr = method.GetCustomAttribute<ScriptMethodAttribute>();
					if (attr == null)
						continue;
					HandlesLuaStateAttribute? handleLua = method.GetCustomAttribute<HandlesLuaStateAttribute>();

					string methodName = attr.MethodName ?? method.Name;

					int luaExt(IntPtr L)
					{
						LuaState innerState = LuaState.FromIntPtr(L);

						if (handleLua != null)
						{
							return (int)method.Invoke(null, [innerState])!;
						}

						int top = innerState.GetTop();

						List<object?> argList = [];
						for (int i = 0; i < top; i++)
						{
							object? arg = LuaToObject(innerState, i + 1, false);
							argList.Add(arg);
						}
						object?[] args = [.. argList];

						try
						{
							object? val = method.Invoke(null, args);
							PushValueToLua(innerState, val);
							return 1;
						}
						catch (Exception ex)
						{
							innerState.Error(ex.Message);
							return 0;
						}
					}

					state.PushCFunction(luaExt, libName + "." + methodName);
					state.SetField(-2, methodName);
				}
			}
			finally
			{
				state.Pop(1);
			}
		}
	}

	public static LuaState NewThread(LuaState from)
	{
		LuaState co = from.NewThread();
		return co;
	}

	private static void TrackThreadReference(Script script, int reference)
	{
		lock (script.LuauThreadReferences)
			script.LuauThreadReferences.Add(reference);
	}

	private static (LuaState Thread, int Ref) RentThread(Script script, LuaState from)
	{
		while (script.LuauIdleThreads.TryPop(out (LuaState Thread, int Ref) idle))
		{
			if (idle.Thread.Status() == LuaStatus.OK && idle.Thread.GetTop() == 0)
			{
				script.LuauRentedThreads.Add(idle.Thread.State);
				return idle;
			}

			ReleaseThreadReference(script, idle.Ref);
		}

		LuaState co = NewThread(from);
		int coRef = from.Ref();
		TrackThreadReference(script, coRef);
		script.LuauRentedThreads.Add(co.State);
		return (co, coRef);
	}

	private static void ReturnThread(Script script, LuaState co, int coRef)
	{
		if (script.LuauRentedThreads.Remove(co.State) && script.ShouldContinue && script.LuauIdleThreads.Count < 16 && co.Status() == LuaStatus.OK)
		{
			co.SetTop(0);
			if (co.IsThreadReset())
			{
				script.LuauIdleThreads.Push((co, coRef));
				return;
			}
		}

		ReleaseThreadReference(script, coRef);
	}

	private static void ReleaseThreadReference(Script script, int reference)
	{
		lock (script.LuauThreadReferences)
		{
			if (!script.LuauThreadReferences.Remove(reference))
				return;
		}

		if (script.LanguageProvider is LuauProvider provider && !provider._disposed && provider.GlobalLuaState.IsAlive)
		{
			provider.GlobalLuaState.Unref(reference);

			if (++provider._releasedThreadsSinceLastGC >= GCStepThreshold)
			{
				provider.GlobalLuaState.GarbageCollector(LuaGC.Step, GCStepSize);
				provider._releasedThreadsSinceLastGC = 0;
			}
		}
	}

	private void ReleaseThreadReferences(Script script)
	{
		int[] references;
		lock (script.LuauThreadReferences)
		{
			references = [.. script.LuauThreadReferences];
			script.LuauThreadReferences.Clear();
		}

		foreach (int reference in references)
			GlobalLuaState.Unref(reference);
	}

	private static async Task RunRentedThread(Script script, LuaState co, int coRef, LuaState? from, int narg)
	{
		try
		{
			await ResumeThread(co, from, narg, threadIsRooted: true);
		}
		finally
		{
			ReturnThread(script, co, coRef);
		}
	}

	/// <summary>
	/// Resume a thread until it ends, yields with coroutine.yield or its script stops.
	/// </summary>
	/// <returns>The last status of the thread. If it is an error, the error value is on top of the thread's stack.</returns>
	private static ValueTask<LuaStatus> RunThread(Script script, LuaState thread, LuaState? from, int narg)
	{
		LuaStatus status = thread.Resume(from, narg);
		Task<int>? task = GetAwaitedTask(script, thread, status);
		return task == null ? new(status) : RunThreadAsync(script, thread, from, task);
	}

	private static async ValueTask<LuaStatus> RunThreadAsync(Script script, LuaState thread, LuaState? from, Task<int>? task)
	{
		LuaStatus status = LuaStatus.Yield;

		while (task != null)
		{
			bool sameRun = task.IsCompleted;
			int narg = 0;
			string? error = null;

			try
			{
				narg = await task;
			}
			catch (Exception e)
			{
				error = (e.InnerException ?? e).Message;
			}

			if (!sameRun)
			{
				if (!CanResume(script, thread))
					return LuaStatus.Break;
				from = null;
			}

			if (error == null)
			{
				status = thread.Resume(from, narg, sameRun);
			}
			else
			{
				thread.PushString(error);
				status = thread.ResumeError(from, sameRun);
			}

			task = GetAwaitedTask(script, thread, status);
		}

		return status;
	}

	private static Task<int>? GetAwaitedTask(Script script, LuaState thread, LuaStatus status)
	{
		return status == LuaStatus.Yield && script.ShouldContinue ? TakeYieldTask(thread) : null;
	}

	/// <summary>
	/// Determine if a thread that yielded for an async function can still take its result.
	/// It can't if the script stopped, or if another thread resumed it and it ended.
	/// </summary>
	internal static bool CanResume(Script script, LuaState thread)
	{
		return script.ShouldContinue && thread.IsAlive && !thread.IsThreadReset();
	}

	/// <summary>
	/// End a function called from Lua with the results of a task, which pushes them and returns their count.
	/// Yields if the task isn't done yet or failed.
	/// </summary>
	internal static int ReturnAsync(Script script, LuaState state, Task<int> task)
	{
		// Nothing after this call may run once the script stopped, so it yields without anything to resume it
		if (script.ShouldContinue)
		{
			if (task.IsCompletedSuccessfully)
			{
				state.SetThreadData(_calledAsyncMarker);
				return task.Result;
			}

			SetYieldTask(state, task);
		}

		return state.Yield(0);
	}

	private static bool IsError([NotNullWhen(true)] LuaStatus? status)
	{
		return status is not (null or LuaStatus.OK or LuaStatus.Yield or LuaStatus.Break);
	}

	public static async Task ResumeThread(LuaState thread, LuaState? from, int narg = 0, bool throwError = false, bool isMainThread = false, bool threadIsRooted = false, ValueTask<LuaStatus>? run = null)
	{
		Script script = GetScriptInstance(thread);
		int? ownedThreadRef = null;

		if (!threadIsRooted)
		{
			lock (thread)
			{
				thread.PushThread();
				ownedThreadRef = thread.Ref();
				TrackThreadReference(script, ownedThreadRef.Value);
			}
		}

		try
		{
			// Callbacks run without a parent thread, so Luau's own nesting limit does not stop a signal that triggers itself
			RuntimeHelpers.EnsureSufficientExecutionStack();

			if (script == null)
			{
				PT.PrintErr("Script not present in registry");
				return;
			}

			if (run == null)
			{
				if (!script.ShouldContinue) return;

				if (!thread.IsAlive)
				{
					PT.PrintErr("Pointer's null");
					return;
				}

				run = RunThread(script, thread, from, narg);
			}

			LuaStatus status = await run.Value;

			if (script.ShouldContinue && IsError(status))
				throw new Exception(thread.ToString(-1));
		}
		catch (Exception e)
		{
			if (!script.ShouldContinue)
				return;

			e = e.InnerException ?? e;

			string errorMsg = e.Message;

			if (e is SEHException)
			{
				errorMsg = thread.ToString(-1) ?? e.Message;
			}

			if (isMainThread)
			{
				script.LuauMainThread = null;
			}

			if (throwError)
			{
				throw new LuaState.LuaException(errorMsg);
			}
			else
			{
				string errContent = $"[{script.LuaPath}] {e.Message}";
				string? traceback;
				lock (thread)
				{
					traceback = thread.DebugTrace();
				}

				if (traceback != null)
				{
					errContent = errContent + "\nstacktrace:\n" + traceback;
				}

				script.SignalError(e.Message, thread);

				GetLogger(thread).LogError(script, errContent);
			}
		}
		finally
		{
			if (ownedThreadRef.HasValue)
				ReleaseThreadReference(script, ownedThreadRef.Value);
		}
	}

	private static string BuildLog(LuaState lua)
	{
		int n = lua.GetTop();
		string?[] strings = new string?[n];
		for (int i = 0; i < n; i++)
		{
			strings[i] = lua.LauxToString(i + 1);
			lua.Pop(1);
		}
		return string.Join('\t', strings);
	}

	public static int LuaPrint(IntPtr L)
	{
		LuaState lua = LuaState.FromIntPtr(L);
		string logInfo = BuildLog(lua);

		Script script = GetScriptInstance(lua);
		LogDispatcher logger = GetLogger(lua);
		logger.LogInfo(script, logInfo);
		return 0;
	}

	public static int LuaWarn(IntPtr L)
	{
		LuaState lua = LuaState.FromIntPtr(L);
		string logInfo = BuildLog(lua);

		Script script = GetScriptInstance(lua);
		LogDispatcher logger = GetLogger(lua);
		logger.LogWarning(script, logInfo);
		return 0;
	}

	public static int LuaWait(IntPtr L)
	{
		LuaState lua = LuaState.FromIntPtr(L);
		Script script = GetScriptInstance(lua);

		float seconds = lua.IsNumber(1) ? (float)lua.ToNumber(1) : 0;

		return ReturnAsync(script, lua, WaitAsync(script, lua, seconds));
	}

	private static async Task<int> WaitAsync(Script script, LuaState lua, float seconds)
	{
		long start = Stopwatch.GetTimestamp();
		Task task = seconds > 0
			? Globals.Singleton.WaitAsync(seconds, script.LuauStopToken)
			: Globals.Singleton.WaitPhysicsFrame(script.LuauStopToken);
		await task.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);

		if (!CanResume(script, lua))
			return 0;

		lua.PushNumber(Stopwatch.GetElapsedTime(start).TotalSeconds);
		return 1;
	}

	public int LuaTime(IntPtr L)
	{
		LuaState lua = LuaState.FromIntPtr(L);
		Script script = GetScriptInstance(lua);

		PushValueToLua(lua, script.Root.UpTime);

		return 1;
	}

	public int LuaRequire(IntPtr L)
	{
		LuaState state = LuaState.FromIntPtr(L);

		object? obj = LuaToObject(state, 1);

		ModuleScript? ms = null;
		string? source = null;
		string chunkName = "";

		if (obj != null && obj is ModuleScript moduleScript)
		{
			ms = moduleScript;
			source = ms.Source;
			chunkName = moduleScript.LuaPath;
		}

		if (ms == null || source == null)
		{
			return 0;
		}

		Script script = GetScriptInstance(state);

		// Return existing if already required
		if (ms.LuauState != null)
		{
			if (ms.CachedLuauResultRef.HasValue)
			{
				state.GetRef(ms.CachedLuauResultRef.Value);
				return 1;
			}

			if (ms.LuauLoadError != null)
				GetLogger(state).LogWarning(script, ms.LuauLoadError);

			// Modules that require each other would wait forever, the last one gets nothing instead
			if (ms.LuauLoading == null || IsWaitingFor(ms, script))
				return 0;

			return ReturnAsync(script, state, WaitForModuleAsync(script, state, ms, ms.LuauLoading.Task));
		}

		LuaState co;
		try
		{
			co = InitializeScript(ms);
		}
		catch (Exception ex)
		{
			Close(ms);
			return state.Error(ex.Message);
		}
		co.PushThread();
		int coRef = co.Ref();
		TrackThreadReference(ms, coRef);

		// Global to identify if calling from server/client
		bool isClient = script is ClientScript;
		co.PushBoolean(isClient);
		co.SetGlobal("_CLIENT");
		co.PushBoolean(!isClient);
		co.SetGlobal("_SERVER");

		Exception? capturedException1 = null;

		// Try compile
		try
		{
			ms.TryCompile();
		}
		catch (Exception e)
		{
			capturedException1 = e;
		}

		if (capturedException1 != null)
		{
			string error = co.ToString(-1) ?? capturedException1.Message;
			ReleaseThreadReference(ms, coRef);
			Close(ms);
			return state.Error(error);
		}

		Exception? capturedException2 = null;

		// Load source
		try
		{
			co.Load(chunkName, ms.Bytecode!);
		}
		catch (Exception ex)
		{
			capturedException2 = ex;
		}

		// Caught error
		if (capturedException2 != null)
		{
			string error = co.ToString(-1) ?? capturedException2.Message;
			ReleaseThreadReference(ms, coRef);
			Close(ms);
			return state.Error(error);
		}

		TaskCompletionSource<int> tcs = new();

		_ = HandleRequireAsync(co, state, coRef, chunkName, tcs, ms, script);

		return ReturnAsync(script, state, tcs.Task.WaitAsync(script.LuauStopToken));
	}

	private static async Task HandleRequireAsync(LuaState co, LuaState state, int coRef, string chunkName, TaskCompletionSource<int> tcs, ModuleScript ms, Script caller)
	{
		CancellationToken callerStopToken = caller.LuauStopToken;
		ModuleScript? callerModule = caller as ModuleScript;
		TaskCompletionSource loading = new();
		ms.LuauLoading = loading;
		callerModule?.LuauWaitingFor.Add(ms);

		int nresults = 0;
		try
		{
			await ResumeThread(co, state, 0, true, threadIsRooted: true);

			if (ms.ShouldContinue && co.GetTop() > 0)
			{
				co.PushValue(1);
				ms.CachedLuauResultRef = co.Ref();

				if (!callerStopToken.IsCancellationRequested && CanResume(caller, state))
				{
					int count = co.GetTop();
					co.XMove(state, count);
					nresults = count;
				}
			}
		}
		catch (Exception ex)
		{
			ms.LuauLoadError = $"Failure when requiring {chunkName}: {ex.Message}";
		}

		ms.LuauLoading = null;
		callerModule?.LuauWaitingFor.Remove(ms);

		ReleaseThreadReference(ms, coRef);

		if (ms.LuauLoadError == null)
			tcs.TrySetResult(nresults);
		else
			tcs.TrySetException(new Exception(ms.LuauLoadError));

		// The first script that required the module continues before the ones that waited for it
		loading.TrySetResult();
	}

	private static async Task<int> WaitForModuleAsync(Script script, LuaState state, ModuleScript ms, Task loading)
	{
		ModuleScript? module = script as ModuleScript;
		module?.LuauWaitingFor.Add(ms);
		await loading.WaitAsync(_moduleLoadTimeout, script.LuauStopToken).ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
		module?.LuauWaitingFor.Remove(ms);

		if (!CanResume(script, state))
			return 0;

		if (!loading.IsCompleted)
			GetLogger(state).LogWarning(script, $"Module '{ms.Name}' has not returned yet, so require gives nil");
		else if (ms.LuauLoadError != null)
			GetLogger(state).LogWarning(script, ms.LuauLoadError);

		if (!ms.CachedLuauResultRef.HasValue)
			return 0;

		state.GetRef(ms.CachedLuauResultRef.Value);
		return 1;
	}

	private static bool IsWaitingFor(ModuleScript ms, Script script)
	{
		return ms == script || ms.LuauWaitingFor.Any(module => IsWaitingFor(module, script));
	}

	public static int LuaSpawn(IntPtr L)
	{
		LuaState state = LuaState.FromIntPtr(L);
		Script script = GetScriptInstance(state);

		if (!state.IsFunction(1))
		{
			state.Error("spawn requires a function");
			return 0;
		}

		int numArgs = state.GetTop() - 1;
		(LuaState co, int coRef) = RentThread(script, state);
		state.XMove(co, numArgs + 1);

		_ = RunRentedThread(script, co, coRef, null, numArgs);

		return 0;
	}


	public int LuaPCall(IntPtr L)
	{
		LuaState state = LuaState.FromIntPtr(L);
		Script script = GetScriptInstance(state);
		if (!state.IsFunction(1))
		{
			state.Error("pcall requires a function");
			return 0;
		}

		if (!script.ShouldContinue)
			return state.Yield(0);

		int nargs = state.GetTop() - 1;
		(LuaState co, int coRef) = RentThread(script, state);
		state.XMove(co, nargs + 1);

		return ReturnAsync(script, state, PCallAsync(script, state, co, coRef, nargs));
	}

	private static async Task<int> PCallAsync(Script script, LuaState state, LuaState co, int coRef, int nargs)
	{
		try
		{
			LuaStatus status = await RunThread(script, co, state, nargs);
			if (!CanResume(script, state))
				return 0;

			// Threads that yielded with coroutine.yield count as completed
			int nresults = IsError(status) ? 1 : co.GetTop();
			state.PushBoolean(!IsError(status));
			co.XMove(state, nresults);
			return 1 + nresults;
		}
		catch (Exception ex)
		{
			state.PushBoolean(false);
			state.PushString(ex.InnerException?.Message ?? ex.Message);
			return 2;
		}
		finally
		{
			ReturnThread(script, co, coRef);
		}
	}

	public static int LuaTick(IntPtr L)
	{
		LuaState state = LuaState.FromIntPtr(L);
		state.PushNumber((double)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds);
		return 1;
	}

	public static int LuaCoroutineResume(IntPtr L)
	{
		LuaState lua = LuaState.FromIntPtr(L);

		if (!lua.IsThread(1))
		{
			return lua.Error("coroutine.resume requires a thread");
		}

		LuaState thread = lua.ToThread(1, allowDead: true);
		LuaStatus? status = ResumeCoroutine(lua, thread, 1, lua.GetTop() - 1);

		if (IsError(status))
		{
			// The error is already in place if the coroutine tried to resume itself
			thread.XMove(lua, 1);
			lua.PushBoolean(false);
			lua.Insert(-2);
			return 2;
		}

		lua.PushBoolean(true);
		return 1 + MoveCoroutineResults(lua, thread, status);
	}

	/// <summary>
	/// Resume a coroutine created by a script.
	/// </summary>
	/// <returns>The status of the coroutine, or null if it continues in the background because it waits for an async function.</returns>
	private static LuaStatus? ResumeCoroutine(LuaState lua, LuaState thread, int threadIndex, int narg)
	{
		// A coroutine stops with the script that created it, such as a module, and not with the one that resumes it
		Script script = GetScriptInstance(thread);
		lua.XMove(thread, narg);
		if (thread.GetThreadData() == _calledAsyncMarker)
			thread.SetThreadData(IntPtr.Zero);

		ValueTask<LuaStatus> run = RunThread(script, thread, lua, narg);
		if (run.IsCompleted)
			return run.GetAwaiter().GetResult();

		lua.PushValue(threadIndex);
		int threadRef = lua.Ref();
		TrackThreadReference(script, threadRef);
		_ = FinishCoroutineAsync(script, thread, threadRef, run);
		return null;
	}

	private static async Task FinishCoroutineAsync(Script script, LuaState thread, int threadRef, ValueTask<LuaStatus> run)
	{
		try
		{
			await ResumeThread(thread, null, threadIsRooted: true, run: run);
		}
		finally
		{
			ReleaseThreadReference(script, threadRef);
		}
	}

	private static int MoveCoroutineResults(LuaState lua, LuaState thread, LuaStatus? status)
	{
		if (status == null) return 0;

		int nresults = thread.GetTop();
		thread.XMove(lua, nresults);
		return nresults;
	}

	public static int LuaCoroutineRunning(IntPtr L)
	{
		LuaState lua = LuaState.FromIntPtr(L);
		GetScriptInstance(lua)?.LuauRentedThreads.Remove(L);

		if (lua.PushThread())
			lua.PushNil();

		return 1;
	}

	public static int LuaCoroutineWrap(IntPtr L)
	{
		LuaState lua = LuaState.FromIntPtr(L);

		if (!lua.IsFunction(1))
		{
			return lua.Error("coroutine.wrap requires a function");
		}

		LuaState newThread = NewThread(lua);
		lua.PushValue(1);
		lua.XMove(newThread, 1);

		lua.PushCFunction(AuxCoroutineWrap, n: 1);

		return 1;
	}

	private static int AuxCoroutineWrap(IntPtr L)
	{
		LuaState lua = LuaState.FromIntPtr(L);

		LuaState thread = lua.ToThread(LuaState.UpValIndex(1), allowDead: true);
		LuaStatus? status = ResumeCoroutine(lua, thread, LuaState.UpValIndex(1), lua.GetTop());

		if (!IsError(status))
			return MoveCoroutineResults(lua, thread, status);

		// Scripts use wrap to run functions in the background. An error after an async function is only logged
		// and doesn't end the caller, no matter if the function had to wait
		if (thread.GetThreadData() == _calledAsyncMarker)
		{
			_ = ResumeThread(thread, null, threadIsRooted: true, run: new(status.Value));
			return 0;
		}

		if (thread.IsString(-1))
			return lua.Error(thread.ToString(-1)!);

		thread.XMove(lua, 1);
		return lua.Error();
	}

#if DEBUG
	public static int LuaDMTestQuit(IntPtr L)
	{
		LuaState lua = LuaState.FromIntPtr(L);

		if (!lua.IsNumber(1))
		{
			return lua.Error("quit requires an exit code");
		}

		Globals.Singleton.Quit(force: true, code: (int)lua.ToNumber(1));

		return 0;
	}

#endif

	/// <summary>
	/// Set the task that resumes the thread after it yields. The result is the number of values pushed to the thread.
	/// </summary>
	public static void SetYieldTask(LuaState state, Task<int> tsk)
	{
		TakeYieldTask(state);
		state.SetThreadData(GCHandle.ToIntPtr(GCHandle.Alloc(tsk)));
	}

	private static Task<int>? TakeYieldTask(LuaState state)
	{
		IntPtr ptr = state.GetThreadData();
		if (ptr == IntPtr.Zero || ptr == _calledAsyncMarker)
			return null;

		GCHandle handle = GCHandle.FromIntPtr(ptr);
		Task<int> task = (Task<int>)handle.Target!;
		handle.Free();
		state.SetThreadData(_calledAsyncMarker);

		return task;
	}

	public void PushValueToLua(LuaState state, object? value)
	{
		if (value == null)
		{
			state.PushNil();
			return;
		}

		if (value is NetworkedObject networkedObject)
		{
			PushCSClass(state, networkedObject);
			return;
		}

		if (TryPushValueType(state, value))
		{
			return;
		}

		switch (value)
		{
			case string strVal:
				state.PushString(strVal);
				break;
			case int intVal:
				state.PushNumber(intVal);
				break;
			case uint uintVal:
				state.PushNumber(uintVal);
				break;
			case long longVal:
				state.PushNumber(longVal);
				break;
			case ulong ulongVal:
				state.PushNumber(ulongVal);
				break;
			case double dblVal:
				state.PushNumber(dblVal);
				break;
			case decimal decimalVal:
				state.PushNumber((double)decimalVal);
				break;
			case float flVal:
				state.PushNumber(flVal);
				break;
			case bool boolVal:
				state.PushBoolean(boolVal);
				break;
			case byte[] byteArrayVal:
				state.PushBuffer(byteArrayVal);
				break;
			case Variant variantVal:
				PushCSClass(state, PTVariant.FromGDClass(variantVal));
				break;
			case IScriptObject sc:
				PushCSClass(state, sc);
				break;
			case IDictionary<string, object> dict:
				state.NewTable(0, dict.Count);
				foreach ((string key, object val) in dict)
				{
					PushValueToLua(state, val);
					state.SetField(-2, key);
				}
				break;
			case IDictionary<object, object> odict:
				state.NewTable(0, odict.Count);
				foreach ((object key, object val) in odict)
				{
					PushValueToLua(state, key);
					PushValueToLua(state, val);
					state.SetTable(-3);
				}
				break;
			case IDictionary otherDict:
				state.NewTable(0, otherDict.Count);
				foreach (DictionaryEntry entry in otherDict)
				{
					PushValueToLua(state, entry.Key);
					PushValueToLua(state, entry.Value);
					state.SetTable(-3);
				}
				break;
			case IList list:
				state.NewTable(list.Count);
				for (int i = 0; i < list.Count; i++)
				{
					PushValueToLua(state, list[i]);
					state.RawSetInteger(-2, i + 1);
				}
				break;
			case IEnumerable enumerable:
				object?[] array = [.. enumerable];
				state.NewTable(array.Length);
				for (int i = 0; i < array.Length; i++)
				{
					PushValueToLua(state, array[i]);
					state.RawSetInteger(-2, i + 1);
				}
				break;
			case LuaState thread:
				thread.PushThread();
				thread.XMove(state, 1);
				break;
			case Enum enumVal:
				PushEnum(state, enumVal.GetType(), Convert.ToInt32(enumVal));
				break;
			default:
				GD.PushError("PushValueToLua Unsupported type: ", value.GetType());
				state.PushNil();
				break;
		}
	}

	public static void DebugShowStack(LuaState lua)
	{
		int top = lua.GetTop();
		PT.Print($"Debug stack {top} ---");

		for (int i = -2; i <= top; i++)
		{
			LuaType t = lua.Type(i);
			PT.Print($"[{i}] {lua.Type(i)} {lua.TypeName(i)}");
			if (t == LuaType.String)
			{
				PT.Print("CONTENT: ", lua.ToString(i));
			}
			else if (t == LuaType.UserData)
			{
				PT.Print("CONTENT: ", lua.ToUserData(i));
			}
		}
	}

	public object? LuaToObject(LuaState state, int index, bool convertToGD = true, bool getAsFunction = false)
	{
		return LuaToObjectInternal(state, index, convertToGD, getAsFunction);
	}

	/// <summary>
	/// Convert an argument for a method of <see cref="PTSignal"/>. Signals count their connections,
	/// so a function that was never passed to anything else is freed with its last connection.
	/// </summary>
	internal object? LuaToSignalArgument(LuaState state, int index)
	{
		return LuaToObjectInternal(state, index, forSignal: true);
	}

	private object? LuaToObjectInternal(LuaState state, int index, bool convertToGD = true, bool getAsFunction = false, ConvertedTable? parent = null, bool forSignal = false)
	{
		LuaType type = state.Type(index);
		if (type == LuaType.Number) return state.ToNumber(index);
		if (type == LuaType.String) return state.ToString(index);
		if (type == LuaType.Boolean) return state.ToBoolean(index);
		if (type == LuaType.Vector)
		{
			Vector3 vector3 = state.ToVector(index);
			return convertToGD ? vector3 : PTVector3.FromGDClass(vector3);
		}
		if (type == LuaType.UserData)
		{
			IntPtr ptr = state.ToUserData(index);
			if (ptr == IntPtr.Zero)
			{
				GD.PushError("Pointer null");
				return null;
			}

			switch (state.UserDataTag(index))
			{
				case Vector2Tag:
					Vector2 vector2 = ReadInline<Vector2>(ptr);
					return convertToGD ? vector2 : PTVector2.FromGDClass(vector2);
				case ColorTag:
					Color color = ReadInline<Color>(ptr);
					return convertToGD ? color : PTColor.FromGDClass(color);
				case QuaternionTag:
					Quaternion quaternion = ReadInline<Quaternion>(ptr);
					return convertToGD ? quaternion : PTQuaternion.FromGDClass(quaternion);
				case BoundsTag:
					Aabb aabb = ReadInline<Aabb>(ptr);
					return convertToGD ? aabb : PTBounds.FromGDClass(aabb);
			}

			IntPtr handlePtr = Marshal.ReadIntPtr(ptr);

			// Convert back to a GCHandle
			GCHandle handle = GCHandle.FromIntPtr(handlePtr);

			// Get original managed object
			object? obj = handle.Target;

			if (obj is IScriptGDObject gdData && convertToGD)
			{
				return gdData.ToGDClass();
			}

			if (obj is IScriptObject data)
			{
				return data;
			}

			// Handle enum
			if (obj is int i)
			{
				return i;
			}
		}
		else if (type == LuaType.Function && getAsFunction) // PTFunction
		{
			Script script = GetScriptInstance(state);

			LuaState mainState = script.LuauState ?? throw new Exception("INTERNAL BUG: No main thread");

			FunctionReference function = AddFunctionReference(script, state, index);
			int funcRef = function.RefID;

			PTFunction del = new(async (args) =>
			{
				if (!mainState.IsAlive) return [];

				LuaState co;
				int coRef;

				lock (mainState)
				{
					(co, coRef) = RentThread(script, mainState);

					mainState.GetRef(funcRef);
					mainState.XMove(co, 1);

					foreach (object? arg in args)
					{
						PushValueToLua(co, arg);
					}
				}

				try
				{
					await ResumeThread(co, null, args.Length, true, threadIsRooted: true);
					if (!script.ShouldContinue) return [];

					int top = co.GetTop();
					List<object?> returnArgs = [];

					if (top > 0)
					{
						for (int i = 1; i <= top; i++)
						{
							returnArgs.Add(LuaToObject(co, i));
						}
					}
					return [.. returnArgs];
				}
				finally
				{
					ReturnThread(script, co, coRef);
				}
			})
			{
				LangProvider = this,
				FromScript = script
			};

			function.Owner = new(del);

			return del;
		}
		else if (type == LuaType.Function && !getAsFunction) // PTCallback
		{
			IntPtr funcPtr = state.ToPointer(index);
			if (_ptrToCallback.TryGetValue(funcPtr, out FunctionReference? cached) && cached.Owner.TryGetTarget(out object? owner))
			{
				cached.UsedOutsideSignals |= !forSignal;
				return owner;
			}

			Script script = GetScriptInstance(state);

			LuaState mainState = script.LuauState ?? throw new Exception("INTERNAL BUG: No main thread");

			FunctionReference function = AddFunctionReference(script, state, index);
			function.FuncPtr = funcPtr;
			function.UsedOutsideSignals = !forSignal;
			int funcRef = function.RefID;

			PTCallback del = new(async (args) =>
			{
				if (function.Released || !mainState.IsAlive) return;

				LuaState co;
				int coRef;

				lock (mainState)
				{
					(co, coRef) = RentThread(script, mainState);

					mainState.GetRef(funcRef);
					mainState.XMove(co, 1);

					foreach (object? arg in args)
					{
						PushValueToLua(co, arg);
					}
				}

				try
				{
					await ResumeThread(co, null, args.Length, threadIsRooted: true);
				}
				finally
				{
					ReturnThread(script, co, coRef);
				}
			})
			{
				LangProvider = this,
				FromScript = script,
				LuauFunction = function
			}
		;

			function.Owner = new(del);
			_ptrToCallback[funcPtr] = function;

			return del;
		}
		else if (type == LuaType.Table)
		{
			return TableToObject(state, index, convertToGD, parent);
		}
		else if (type == LuaType.Buffer)
		{
			return state.ToBuffer(index);
		}
		else if (type == LuaType.Thread)
		{
			return state.ToThread(index);
		}
		return null;
	}

	/// <summary>
	/// Convert a table to an array if it only has positive integer keys, otherwise to a dictionary.
	/// </summary>
	private object? TableToObject(LuaState state, int index, bool convertToGD, ConvertedTable? parent)
	{
		ConvertedTable table = new(state.ToPointer(index), parent);
		if (table.IsCircular())
			return null;

		RuntimeHelpers.EnsureSufficientExecutionStack();
		int absindex = state.AbsIndex(index);
		int startTop = state.GetTop();
		state.CheckStack(3);

		// Most tables are sequences, their keys arrive in order
		object?[] sequence = new object?[state.ObjLen(absindex)];
		int sequenceLength = 0;
		Dictionary<int, object?>? intKeyed = null;
		Dictionary<object, object?>? otherKeyed = null;

		try
		{
			state.PushNil(); // first key
			while (state.Next(absindex))
			{
				double n = state.IsNumber(-2) ? state.ToNumber(-2) : 0;
				int intKey = (int)n;
				if (intKey < 1 || Math.Abs(n - intKey) >= 1e-10)
				{
					otherKeyed ??= [];
					otherKeyed[LuaToObjectInternal(state, -2, convertToGD, false, table) ?? ""]
						= LuaToObjectInternal(state, -1, convertToGD, false, table);
				}
				else if (intKeyed == null && intKey == sequenceLength + 1 && intKey <= sequence.Length)
				{
					sequence[sequenceLength++] = LuaToObjectInternal(state, -1, convertToGD, false, table);
				}
				else
				{
					intKeyed ??= [];
					intKeyed[intKey] = LuaToObjectInternal(state, -1, convertToGD, false, table);
				}
				state.Pop(1);
			}
		}
		finally
		{
			// Clean up stack on error
			state.SetTop(startTop);
		}

		if (intKeyed == null)
		{
			if (sequenceLength == 0)
				return otherKeyed ?? [];
			if (otherKeyed == null)
				return sequence;
		}

		int intCount = sequenceLength + (intKeyed?.Count ?? 0);

		if (otherKeyed == null)
		{
			int maxIndex = intKeyed!.Keys.Max();
			if (maxIndex <= MaxSparseArrayLength || maxIndex <= intCount * 4L)
			{
				Array.Resize(ref sequence, Math.Max(maxIndex, sequenceLength));
				foreach ((int key, object? val) in intKeyed)
				{
					sequence[key - 1] = val;
				}
				return sequence;
			}
		}

		Dictionary<object, object?> dict = new(intCount + (otherKeyed?.Count ?? 0));
		for (int i = 0; i < sequenceLength; i++)
		{
			dict[i + 1] = sequence[i];
		}
		foreach ((int key, object? val) in intKeyed ?? [])
		{
			dict[key] = val;
		}
		foreach ((object key, object? val) in otherKeyed ?? [])
		{
			dict[key] = val;
		}
		return dict;
	}

	public void PushCSClass(LuaState lua, IScriptObject obj)
	{
		PushCSClassInternal(lua, obj, null);
	}

	public void PushCSClass(LuaState lua, [DynamicallyAccessedMembers(DynamicallyAccessedTypes)] Type type)
	{
		PushCSClassInternal(lua, null, type);
	}

	public void PushEnumTable(LuaState lua, Type specifyType)
	{
		lua.NewTable();
		foreach (string item in Enum.GetNames(specifyType))
		{
			object value = Enum.Parse(specifyType, item);
			int v = Convert.ToInt32(value);

			PushEnum(lua, specifyType, v);
			lua.SetField(-2, item);
		}
	}

	private void PushEnumMetatable(LuaState lua, Type type)
	{
		// doubles as both the metatable AND the value cache for the enum

		if (_enumMetatableRefs.TryGetValue(type, out int metatableRef))
		{
			lua.GetRef(metatableRef);
			return;
		}

		lua.NewTable();
		lua.PushValue(-1);
		_enumMetatableRefs[type] = lua.Ref();

		int toStringFunc(IntPtr L)
		{
			LuaState state = LuaState.FromIntPtr(L);

			object? val = LuaToObject(state, 1);

			if (val is int i)
			{
				state.PushString(type.Name + "." + (Enum.GetName(type, i) ?? ""));
			}
			else
			{
				state.PushString(type.Name);
			}

			return 1;
		}

		int safeToStringFunc(IntPtr L)
		{
			Exception? caughtException;

			try
			{
				return toStringFunc(L);
			}
			catch (Exception ex)
			{
				caughtException = ex;
			}

			if (caughtException != null)
			{
				LuaState state = LuaState.FromIntPtr(L);
				return state.Error(caughtException.InnerException?.Message ?? caughtException.Message);
			}

			return 0;
		}

		lua.PushCFunction(safeToStringFunc, "__tostring");
		lua.SetField(-2, "__tostring");

		lua.PushBoolean(false);
		lua.SetField(-2, "__metatable");
	}

	public void PushEnum(LuaState lua, Type type, int value)
	{
		PushEnumMetatable(lua, type);
		lua.RawGetInteger(-1, value);
		if (lua.IsNil(-1))
		{
			lua.Pop(1); // pop nil

			lua.PushObject<object>(value);
			lua.PushValue(-2); // copy metatable
			lua.SetMetaTable(-2); // pop copy of metatable

			lua.PushValue(-1); // copy userdata
			lua.RawSetInteger(-3, value); // pop copy of userdata
		}
		lua.Remove(-2); // pop metatable
	}

	private static int GetRegKeyFromObj(object obj)
	{
		if (obj is NetworkedObject networkedObject)
		{
			if (networkedObject.LuauObjectID == 0)
				networkedObject.LuauObjectID = Interlocked.Increment(ref _nextObjectID);
			return networkedObject.LuauObjectID;
		}

		return (int)_objectIDS.GetValue(
			obj,
			_ => Interlocked.Increment(ref _nextObjectID)
		);
	}

	private void PushCSClassInternal(LuaState lua, IScriptObject? obj, [DynamicallyAccessedMembers(DynamicallyAccessedTypes)] Type? specifyType = null)
	{
		if (!lua.IsAlive)
		{
			PT.PrintErr("LuaState state is dead");
			return;
		}

		if (TryPushValueType(lua, obj))
			return;

		object objKey = (object?)obj ?? specifyType!;
		Type type = specifyType ?? obj!.GetType();
		bool isValueType = type.IsValueType || (obj != null ? obj is IScriptGDObject : typeof(IScriptGDObject).IsAssignableFrom(type));

		if (!isValueType)
		{
			// Non-value types, check weak cache
			int regKey = GetRegKeyFromObj(objKey);
			if (GetFromWeakCache(lua, regKey))
				return;

			lua.PushObject(objKey);
			ApplyMetatable(lua, type);
			SetInWeakCache(lua, regKey);
		}
		else
		{
			// Value types, push fresh userdata but reuse metatable
			lua.PushObject(objKey);
			ApplyMetatable(lua, type);
		}

		// Perform bounded incremental GC work after allocations
		if (++_allocsSinceLastGC >= GCStepThreshold)
		{
			lua.GarbageCollector(LuaGC.Step, GCStepSize);
			_allocsSinceLastGC = 0;
		}
	}

	private bool TryPushValueType(LuaState lua, object? value)
	{
		switch (value)
		{
			case Vector3 vector3:
				lua.PushVector(vector3);
				return true;
			case PTVector3 vector3:
				lua.PushVector(vector3.vector);
				return true;
			case Vector2 vector2:
				PushInline(lua, Vector2Tag, vector2, typeof(PTVector2));
				return true;
			case PTVector2 vector2:
				PushInline(lua, Vector2Tag, vector2.vector, typeof(PTVector2));
				return true;
			case Color color:
				PushInline(lua, ColorTag, color, typeof(PTColor));
				return true;
			case PTColor color:
				PushInline(lua, ColorTag, color.color, typeof(PTColor));
				return true;
			case Quaternion quaternion:
				PushInline(lua, QuaternionTag, quaternion, typeof(PTQuaternion));
				return true;
			case PTQuaternion quaternion:
				PushInline(lua, QuaternionTag, quaternion.quat, typeof(PTQuaternion));
				return true;
			case Aabb aabb:
				PushInline(lua, BoundsTag, aabb, typeof(PTBounds));
				return true;
			case PTBounds bounds:
				PushInline(lua, BoundsTag, bounds.aabb, typeof(PTBounds));
				return true;
		}

		return false;
	}

	private unsafe void PushInline<T>(LuaState lua, int tag, T value, [DynamicallyAccessedMembers(DynamicallyAccessedTypes)] Type type) where T : unmanaged
	{
		if (!_inlineMetatables[tag])
		{
			PushMetatable(lua, type);
			lua.SetUserDataMetaTable(tag);
			_inlineMetatables[tag] = true;
		}

		*(T*)lua.NewUserDataTaggedWithMetaTable((UIntPtr)sizeof(T), tag) = value;
	}

	internal void PushVector2(LuaState lua, Vector2 value) => PushInline(lua, Vector2Tag, value, typeof(PTVector2));

	internal void PushColor(LuaState lua, Color value) => PushInline(lua, ColorTag, value, typeof(PTColor));

	internal void PushQuaternion(LuaState lua, Quaternion value) => PushInline(lua, QuaternionTag, value, typeof(PTQuaternion));

	private static unsafe T ReadInline<T>(IntPtr ptr) where T : unmanaged
	{
		return *(T*)ptr;
	}

	private static bool TryReadInline<T>(LuaState lua, int index, int tag, out T value) where T : unmanaged
	{
		IntPtr ptr = lua.ToUserDataTagged(index, tag);
		value = ptr != IntPtr.Zero ? ReadInline<T>(ptr) : default;
		return ptr != IntPtr.Zero;
	}

	internal static bool TryReadVector2(LuaState lua, int index, out Vector2 value) => TryReadInline(lua, index, Vector2Tag, out value);

	internal static bool TryReadColor(LuaState lua, int index, out Color value) => TryReadInline(lua, index, ColorTag, out value);

	internal static bool TryReadQuaternion(LuaState lua, int index, out Quaternion value) => TryReadInline(lua, index, QuaternionTag, out value);

	internal static void WriteBackInline(LuaState lua, int index, object? target)
	{
		switch (target)
		{
			case PTVector2 vector2:
				WriteInline(lua, index, Vector2Tag, vector2.vector);
				break;
			case PTColor color:
				WriteInline(lua, index, ColorTag, color.color);
				break;
			case PTQuaternion quaternion:
				WriteInline(lua, index, QuaternionTag, quaternion.quat);
				break;
			case PTBounds bounds:
				WriteInline(lua, index, BoundsTag, bounds.aabb);
				break;
		}
	}

	private static unsafe void WriteInline<T>(LuaState lua, int index, int tag, T value) where T : unmanaged
	{
		IntPtr ptr = lua.ToUserDataTagged(index, tag);
		if (ptr != IntPtr.Zero)
			*(T*)ptr = value;
	}

	private void ApplyMetatable(LuaState lua, [DynamicallyAccessedMembers(DynamicallyAccessedTypes)] Type type)
	{
		PushMetatable(lua, type);
		lua.SetMetaTable(-2);
	}

	private void PushMetatable(LuaState lua, [DynamicallyAccessedMembers(DynamicallyAccessedTypes)] Type type)
	{
		if (_metatableRefs.TryGetValue(type, out int metatableRef))
		{
			lua.GetRef(metatableRef);
		}
		else
		{
			lua.NewTable();

			LuaMetatable metatable = new()
			{
				Lua = lua,
				TargetType = type,
				LangProvider = this,
			};

			metatable.RegisterMetamethods();

			if (!metatable.HasCustomIndex)
			{
				lua.PushCFunction(metatable.IndexWrapper, "__index");
				lua.SetField(-2, "__index");
			}

			if (!metatable.HasCustomNewIndex)
			{
				lua.PushCFunction(metatable.NewIndexWrapper, "__newindex");
				lua.SetField(-2, "__newindex");
			}

			if (!metatable.HasToString)
			{
				lua.PushCFunction(metatable.ToString, "__tostring");
				lua.SetField(-2, "__tostring");
			}

			if (!metatable.HasCustomNameCall)
			{
				lua.PushCFunction(metatable.NameCallWrapper, "__namecall");
				lua.SetField(-2, "__namecall");
			}

			lua.PushString(ProcessTypeName(type));
			lua.SetField(-2, "__type");

			lua.PushBoolean(false);
			lua.SetField(-2, "__metatable");

			// Store in metatable cache
			lua.PushValue(-1);
			_metatableRefs[type] = lua.Ref();
		}
	}

	private static string ProcessTypeName(Type type)
	{
		if (type.IsAssignableTo(typeof(IScriptGDObject)))
		{
			return type.Name.TrimPrefix("PT");
		}
		return type.Name;
	}

	public void FreePTCallback(PTCallback action)
	{
		// Whatever else got the callback may still call it, then it is released once it was garbage collected
		if (action.LuauFunction is not { UsedOutsideSignals: false } function) return;

		if (function.Script.LuauFunctionReferences.Remove(function))
			ReleaseFunctionReference(function);
	}

	private FunctionReference AddFunctionReference(Script script, LuaState state, int index)
	{
		ReleaseUnusedFunctions();

		state.PushValue(index);
		FunctionReference function = new() { Script = script, RefID = state.Ref() };
		script.LuauFunctionReferences.Add(function);
		return function;
	}

	/// <summary>
	/// Release the functions whose callback was garbage collected, at most once per collection
	/// </summary>
	private void ReleaseUnusedFunctions()
	{
		int collection = GC.CollectionCount(1);
		if (collection == _lastFunctionSweepCollection) return;
		_lastFunctionSweepCollection = collection;

		foreach (Script script in _activeScripts)
		{
			script.LuauFunctionReferences.RemoveWhere(function =>
			{
				if (function.Owner.TryGetTarget(out _)) return false;
				ReleaseFunctionReference(function);
				return true;
			});
		}
	}

	private void ReleaseFunctionReference(FunctionReference function)
	{
		function.Released = true;
		GlobalLuaState.Unref(function.RefID);

		// A newer callback for the same function may have taken over the entry
		if (_ptrToCallback.TryGetValue(function.FuncPtr, out FunctionReference? current) && current == function)
			_ptrToCallback.Remove(function.FuncPtr);
	}

	/// <summary>
	/// Get the arguments passed to a __call metamethod, without the called object itself
	/// </summary>
	internal static object?[] GetCallArguments(LuaState state)
	{
		LuauProvider provider = (LuauProvider)GetScriptInstance(state).LanguageProvider;
		object?[] args = new object?[Math.Max(0, state.GetTop() - 1)];
		for (int i = 0; i < args.Length; i++)
		{
			args[i] = provider.LuaToObject(state, i + 2, getAsFunction: true);
		}
		return args;
	}

	public static int InitializeCache(LuaState lua)
	{
		lua.NewTable();

		lua.NewTable();
		lua.PushString("v");
		lua.SetField(-2, "__mode"); // Set __mode = "v"

		lua.SetMetaTable(-2);

		return lua.Ref();
	}

	private bool GetFromWeakCache(LuaState lua, int regKey)
	{
		lua.GetRef(_weakCacheRef);

		lua.RawGetInteger(-1, regKey);

		if (!lua.IsNil(-1))
		{
			lua.Replace(-2);
			return true;
		}

		lua.Pop(2);
		return false;
	}

	private void SetInWeakCache(LuaState lua, int regKey)
	{
		lua.GetRef(_weakCacheRef);
		lua.PushValue(-2);
		lua.RawSetInteger(-2, regKey);
		lua.Pop(1);
	}

	public bool IsReferenced(NetworkedObject obj)
	{
		if (_disposed || obj.LuauObjectID == 0 || !GetFromWeakCache(GlobalLuaState, obj.LuauObjectID)) return false;

		GlobalLuaState.Pop(1);
		return true;
	}

	private static void SetGlobalTablePtr<T>(LuaState state, nint ptr, T value) where T : class
	{
		state.PushLightUserData(ptr);
		state.PushObject(value);
		state.SetTable(LuaState.LUA_GLOBALSINDEX);
	}

	private static T? GetGlobalTablePtr<T>(LuaState state, nint ptr) where T : class
	{
		state.RawGetPointer(LuaState.LUA_GLOBALSINDEX, ptr);
		IntPtr userdata = state.ToUserData(-1);
		state.Pop(1);
		if (userdata == IntPtr.Zero) return null;
		return GCHandle.FromIntPtr(Marshal.ReadIntPtr(userdata)).Target as T;
	}

	public static Script GetScriptInstance(LuaState state)
	{
		IntPtr globals = state.ToPointer(LuaState.LUA_GLOBALSINDEX);
		if (globals == _lastScriptGlobals && _lastScript is { LuauActive: true })
			return _lastScript;

		Script script = GetGlobalTablePtr<Script>(state, _internalScriptPtr)!;
		_lastScriptGlobals = globals;
		_lastScript = script;
		return script;
	}

	public static LogDispatcher GetLogger(LuaState state)
	{
		return GetGlobalTablePtr<LogDispatcher>(state, _loggerPtr)!;
	}

	public void Dispose()
	{
		if (_disposed) return;
		foreach (Script script in _activeScripts.ToArray())
			Close(script);

		_disposed = true;
		GlobalLuaState.Dispose();
	}

	private readonly struct MethodsCacheKey(Type type, string methodName, bool isCompatibility) : IEquatable<MethodsCacheKey>
	{
		public readonly Type Type = type;
		public readonly string MethodName = methodName;
		public readonly bool IsCompatibility = isCompatibility;

		public bool Equals(MethodsCacheKey other)
		{
			return Type == other.Type &&
				   MethodName.Equals(other.MethodName, StringComparison.CurrentCultureIgnoreCase) &&
				   IsCompatibility == other.IsCompatibility;
		}

		public override bool Equals(object? obj)
		{
			return obj is MethodsCacheKey other && Equals(other);
		}

		public override int GetHashCode()
		{
			return HashCode.Combine(
				Type,
				MethodName.ToLowerInvariant(),
				IsCompatibility
			);
		}
	}

	/// <summary>
	/// A table that is being converted to an object, and the table it is a value of.
	/// </summary>
	private sealed class ConvertedTable(IntPtr pointer, ConvertedTable? parent)
	{
		private readonly IntPtr _pointer = pointer;
		private readonly ConvertedTable? _parent = parent;

		public bool IsCircular()
		{
			for (ConvertedTable? table = _parent; table != null; table = table._parent)
			{
				if (table._pointer == _pointer)
					return true;
			}
			return false;
		}
	}

	/// <summary>
	/// Registry reference that keeps a Luau function alive while C# may still call it
	/// </summary>
	internal sealed class FunctionReference
	{
		public Script Script { get; init; } = null!;
		public int RefID { get; init; }
		public IntPtr FuncPtr { get; set; }
		/// <summary>
		/// The <see cref="PTCallback"/> or <see cref="PTFunction"/> that calls the function. Nothing can call it anymore once this was collected.
		/// </summary>
		public WeakReference<object> Owner { get; set; } = null!;
		public bool UsedOutsideSignals { get; set; }
		public bool Released { get; set; }
	}

}
