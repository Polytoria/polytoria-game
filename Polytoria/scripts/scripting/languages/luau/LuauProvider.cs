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

	private static readonly Dictionary<IntPtr, PTCallbackData> _ptrToCallback = [];
	private static readonly Dictionary<PTCallback, IntPtr> _callbackToPtr = [];
	private static readonly LuaUserdataDestructor _userdataDtor = GarbageCollect;

	private static readonly ConditionalWeakTable<object, object> _objectIDS = new();
	private static int _nextObjectID;

	private static IntPtr _lastScriptGlobals;
	private static Script? _lastScript;

	private readonly Dictionary<Type, int> _metatableRefs = [];
	private readonly int[] _inlineMetatableRefs = new int[BoundsTag + 1];
	private readonly Dictionary<Type, int> _enumMetatableRefs = [];
	private readonly Dictionary<Type, int> _enumTableRefs = [];
	private readonly Dictionary<Type, int> _classRefs = [];
	private readonly int? _cloneTableRef;
	private int _weakCacheRef;

	private int _allocsSinceLastGC;
	private int _releasedThreadsSinceLastGC;
	private readonly HashSet<Script> _activeScripts = [];
	private bool _disposed;

	internal LuaState GlobalLuaState = null!;

	private static readonly IntPtr _internalScriptPtr = 0x61;
	private static readonly IntPtr _loggerPtr = 0x67;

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

	public static LuauProvider Singleton { get; private set; } = null!;

	public LuauProvider()
	{
		Singleton = this;
		LuaState state = new();
		GlobalLuaState = state;
		state.InstallCallbacks(ScriptInterfaceInvokers.MemberNames());
		_weakCacheRef = InitializeCache(state);
		state.OpenLibs();

		// Hold the VM's original clone function before any script globals are installed.
		state.GetGlobal("table");
		state.GetField(-1, "clone");
		if (state.IsFunction(-1)) _cloneTableRef = state.Ref();
		else state.Pop(1);
		state.Pop(1);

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
		PT.Print("Running script: ", script.LuaPath);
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

		int enumGlobals = script.Compatibility ? ScriptService.EnumMap.Count + EnumMapCompatibility.Count : 1;
		state.SandboxGlobals(TypeRegistry.InstantiableTypes.Count + _mutableGlobalNames.Count + enumGlobals);

		// Internal script
		SetGlobalTablePtr(state, _internalScriptPtr, script);
		SetGlobalTablePtr(state, _loggerPtr, script.Root.ScriptService.Logger);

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

		// Randomize on start
		GD.Randomize();
		state.GetGlobal("math");
		state.GetField(-1, "randomseed");
		state.PushInteger((long)(GD.Randf() * 100000));
		state.Call(1, 0);
		state.Pop(1);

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
			// Class handles are shared already. Root only these engine types in the VM,
			// leaving all script-specific objects and permission checks below per script.
			if (_classRefs.TryGetValue(type, out int reference))
			{
				state.GetRef(reference);
			}
			else
			{
#pragma warning disable IL2072 // Instantiable types are rooted by the generated type registry.
				PushCSClass(state, type);
#pragma warning restore IL2072
				state.PushValue(-1);
				_classRefs.Add(type, state.Ref());
			}
			state.SetGlobal(name);
		}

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

		PushCSClass(state, typeof(Instance));
		state.SetGlobal("Instance");

		if (!script.Compatibility)
		{
			state.NewTable(0, ScriptService.EnumMap.Count);
		}

		foreach ((string name, Type e) in ScriptService.EnumMap)
		{
			PushEnumTable(state, e);
			if (script.Compatibility)
			{
				state.SetGlobal(name);
			}
			else
			{
				state.SetField(-2, name);
			}
		}

		if (!script.Compatibility)
		{
			state.SetGlobal("Enums");
		}

		// Extra enum compatibility map
		if (script.Compatibility)
		{
			foreach ((string name, Type e) in EnumMapCompatibility)
			{
				PushEnumTable(state, e);
				state.SetGlobal(name);
			}
		}

		state.PushBoolean(script.Root.WorldID == 0);
		state.SetGlobal("_LOCALTEST");

		var mainThread = NewThread(state);
		script.LuauMainThreadRef = state.Ref();
		script.LuauMainThread = mainThread;

		return mainThread;
	}

	public Task CallAsync(Script script, string funcName, object?[]? args)
	{
		if (script.LuauMainThread is not { IsAlive: true } mainThread)
			return Task.FromException(new Exception("Target script is not active"));
		return CallGlobal(script, mainThread, funcName, args, null);
	}

	private Task CallGlobal(Script script, LuaState mainThread, string funcName, object?[]? args, double? frameDelta)
	{
		try
		{
			LuaState co;
			int coRef;
			lock (mainThread)
			{
				// Scripts can replace their hooks at runtime. Look up the current function
				// every tick but don't rent a thread or start an async call for a missing hook.
				mainThread.GetGlobal(funcName);
				if (!mainThread.IsFunction(-1))
				{
					mainThread.Pop(1);
					return Task.CompletedTask;
				}

				(co, coRef) = PrepareCall(script, mainThread, args ?? [], frameDelta);
			}
			return RunFunction(script, co, coRef, mainThread, frameDelta.HasValue ? 1 : args?.Length ?? 0);
		}
		catch (Exception ex)
		{
			return Task.FromException(ex);
		}
	}

	private static async Task RunFunction(Script script, LuaState co, int coRef, LuaState mainThread, int count)
	{
		try
		{
			await ResumeThread(co, mainThread, count, threadIsRooted: true);
		}
		finally
		{
			ReturnThread(script, co, coRef);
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

		// Free function pointer references
		foreach (IntPtr funcPtr in script.LuauFunctionPointers.ToArray())
		{
			if (_ptrToCallback.TryGetValue(funcPtr, out PTCallbackData func))
			{
				func.Released = true;
				if (func.State.IsAlive)
					func.State.Unref(func.RefID);
				func.Callback.Dispose();
				_callbackToPtr.Remove(func.Callback);
			}
			_ptrToCallback.Remove(funcPtr);
		}
		script.LuauFunctionPointers.Clear();

		PTSignal.CleanupScript(script);

		if (_lastScript == script)
		{
			_lastScript = null;
			_lastScriptGlobals = IntPtr.Zero;
		}

		foreach (int reference in script.LuauFunctionReferences)
			state.Unref(reference);
		script.LuauFunctionReferences.Clear();

		if (script is ModuleScript module && module.CachedLuauResultRef.HasValue)
		{
			state.Unref(module.CachedLuauResultRef.Value);
			module.CachedLuauResultRef = null;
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
		if (script.LuauUpdateTask is { IsCompleted: false } || script.LuauMainThread is not { IsAlive: true } thread) return;
		script.LuauUpdateTask = CallGlobal(script, thread, script.Compatibility ? "_update" : "_Update", null, delta);
	}

	public void CallFixedUpdate(Script script, double delta)
	{
		if (script.LuauFixedUpdateTask is { IsCompleted: false } || script.LuauMainThread is not { IsAlive: true } thread) return;
		script.LuauFixedUpdateTask = CallGlobal(script, thread, script.Compatibility ? "_fixed_update" : "_FixedUpdate", null, delta);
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

	// The caller holds the source lock with the function on top. A null array
	// denotes one signal argument, which may itself be nil. Empty calls pass [].
	private (LuaState Thread, int Ref) PrepareCall(Script script, LuaState source, object?[]? args,
		double? frameDelta = null, object? single = null)
	{
		LuaState? co = null;
		int coRef = 0;
		bool moved = false;
		try
		{
			(co, coRef) = RentThread(script, source);
			source.XMove(co, 1);
			moved = true;
			if (frameDelta.HasValue)
				co.PushNumber(frameDelta.Value);
			else if (args == null)
				PushValueToLua(co, single);
			else
			{
				if (args.Length > 8) co.CheckStack(args.Length + 4);
				foreach (object? arg in args) PushValueToLua(co, arg);
			}
			return (co, coRef);
		}
		catch
		{
			if (!moved) source.Pop(1);
			if (co != null) ReturnThread(script, co, coRef);
			throw;
		}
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

	public static async Task ResumeThread(LuaState thread, LuaState? from, int narg = 0, bool throwError = false, bool isMainThread = false, bool threadIsRooted = false)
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
			if (script == null)
			{
				PT.PrintErr("Script not present in registry");
				return;
			}

			bool sameRun = false;
			while (true)
			{
				if (!script.ShouldContinue) return;

				if (!thread.IsAlive)
				{
					PT.PrintErr("Pointer's null");
					break;
				}

				LuaStatus status;
				using (new World.FrameClocks())
					status = thread.Resume(from, narg, sameRun);

				if (!script.ShouldContinue) return;

				if (status == LuaStatus.OK || status == LuaStatus.Break)
				{
					break;
				}
				else if (status == LuaStatus.Yield)
				{
					ThreadData? threadData = GetThreadData(thread);
					if (threadData.HasValue)
					{
						// called via built-in function, wait
						Task<int> tsk = threadData.Value.Task;
						sameRun = tsk.IsCompleted;
						narg = await tsk;
						from = null;
						continue;
					}
					else
					{
						// called via coroutine.yield(), break here
						break;
					}
				}
				else
				{
					throw new Exception(thread.ToString(-1));
				}
			}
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

		double n = lua.IsNumber(1) ? lua.ToNumber(1) : 0;

		TaskCompletionSource<int> tcs = new();

		SetYieldTask(lua, tcs.Task);

		async void RunAsync()
		{
			CancellationToken cancellationToken = script.LuauCancellation?.Token ?? CancellationToken.None;
			Task task = n > 0
				? Globals.Singleton.WaitAsync((float)n, cancellationToken)
				: Globals.Singleton.WaitPhysicsFrame();
			Stopwatch sw = Stopwatch.StartNew();
			try
			{
				if (n > 0)
					await task;
				else
					await task.WaitAsync(cancellationToken);
			}
			catch (OperationCanceledException)
			{
				tcs.TrySetResult(0);
				return;
			}

			if (!script.ShouldContinue || lua.IsThreadReset())
			{
				tcs.TrySetResult(0);
				return;
			}

			lua.PushNumber(sw.Elapsed.TotalSeconds);
			tcs.TrySetResult(1);
		}

		RunAsync();

		return lua.Yield(0);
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

		// Return existing if already required
		if (ms.LuauState != null)
		{
			if (ms.CachedLuauResultRef.HasValue)
			{
				state.GetRef(ms.CachedLuauResultRef.Value);
				return 1;
			}
			return 0;
		}

		Script script = GetScriptInstance(state);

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
		SetYieldTask(state, tcs.Task);

		_ = HandleRequireAsync(co, state, coRef, chunkName, tcs, ms, script);

		return state.Yield(1);
	}

	private static async Task HandleRequireAsync(LuaState co, LuaState state, int coRef, string chunkName, TaskCompletionSource<int> tcs, ModuleScript ms, Script caller)
	{
		try
		{
			await ResumeThread(co, state, 0, true, threadIsRooted: true);
			if (!ms.ShouldContinue)
			{
				tcs.TrySetResult(0);
				return;
			}

			int top = co.GetTop();
			if (top > 0)
			{
				co.PushValue(1);
				ms.CachedLuauResultRef = co.Ref();
			}

			if (!caller.ShouldContinue || !state.IsAlive)
			{
				tcs.TrySetResult(0);
				return;
			}

			if (top > 0)
			{
				co.CheckStack(top);
				for (int i = 1; i <= top; i++)
					co.PushValue(i);
				co.XMove(state, top);
			}
			tcs.TrySetResult(top);
		}
		catch (Exception ex)
		{
			tcs.TrySetException(new Exception($"Failure when requiring {chunkName}: {ex.Message}"));
		}
		finally
		{
			ReleaseThreadReference(ms, coRef);
		}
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

		int argCount = state.GetTop();
		int numArgs = argCount - 1;

		state.PushValue(1);
		int funcRef = state.Ref();

		(LuaState co, int coRef) = RentThread(script, state);

		state.GetRef(funcRef);
		state.XMove(co, 1);

		// Move arguments to the new thread
		if (numArgs > 0)
		{
			state.CheckStack(numArgs);
			for (int i = 2; i <= argCount; i++)
				state.PushValue(i);
			state.XMove(co, numArgs);
		}

		state.Unref(funcRef);

		async void run()
		{
			try
			{
				await ResumeThread(co, null, numArgs, threadIsRooted: true);
			}
			finally
			{
				ReturnThread(script, co, coRef);
			}
		}

		run();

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

		int nargs = state.GetTop() - 1;

		state.PushValue(1);
		int funcRef = state.Ref();
		TrackThreadReference(script, funcRef);
		(LuaState co, int coRef) = RentThread(script, state);

		state.GetRef(funcRef);
		state.XMove(co, 1);

		// Move arguments onto the coroutine stack
		if (nargs > 0)
		{
			state.CheckStack(nargs);
			for (int i = 2; i <= nargs + 1; i++)
			{
				state.PushValue(i);
			}
			state.XMove(co, nargs);
		}

		TaskCompletionSource<int> tcs = new();
		SetYieldTask(state, tcs.Task);

		_ = HandlePCallAsync(co, state, funcRef, coRef, nargs, tcs, script);

		return state.Yield(2);
	}

	private async Task HandlePCallAsync(LuaState co, LuaState state, int funcRef, int coRef, int nargs, TaskCompletionSource<int> tcs, Script script)
	{
		try
		{
			await ResumeThread(co, state, nargs, true, threadIsRooted: true);
			if (!script.ShouldContinue)
			{
				tcs.TrySetResult(0);
				return;
			}
			int nresults = co.GetTop();
			PushValueToLua(state, true);
			if (nresults > 0)
			{
				co.XMove(state, nresults);
			}
			tcs.TrySetResult(1 + nresults);
		}
		catch (Exception ex)
		{
			PushValueToLua(state, false);
			PushValueToLua(state, ex.InnerException?.Message ?? ex.Message);
			tcs.TrySetResult(2);
		}
		finally
		{
			ReleaseThreadReference(script, funcRef);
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

		LuaState thread = lua.ToThread(1);
		int narg = lua.GetTop() - 1;
		lua.XMove(thread, narg);

		LuaStatus status = ResumeThreadDirect(thread, lua, narg, out ThreadData? threadData);

		if (status == LuaStatus.OK || status == LuaStatus.Break)
		{
			lua.PushBoolean(true);

			int nresults = thread.GetTop();
			if (nresults > 0)
			{
				thread.XMove(lua, nresults);
			}

			return 1 + nresults;
		}
		else if (status == LuaStatus.Yield)
		{
			if (threadData.HasValue)
			{
				Script script = GetScriptInstance(lua);
				lua.PushValue(1);
				int threadRef = lua.Ref();
				TrackThreadReference(script, threadRef);
				_ = HandleYieldTaskAsync(thread, threadData.Value.Task, threadRef, script);
				lua.PushBoolean(true);
				return 1;
			}
			else
			{
				lua.PushBoolean(true);

				int nresults = thread.GetTop();
				if (nresults > 0)
				{
					thread.XMove(lua, nresults);
				}

				return 1 + nresults;
			}
		}
		else
		{
			string errorMessage = thread.ToString(-1)!;
			lua.PushBoolean(false);
			lua.PushString(errorMessage);

			return 2;
		}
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

		LuaState thread = lua.ToThread(LuaState.UpValIndex(1));
		int narg = lua.GetTop();
		lua.XMove(thread, narg);

		LuaStatus status = ResumeThreadDirect(thread, lua, narg, out ThreadData? threadData);

		if (status == LuaStatus.OK || status == LuaStatus.Break)
		{
			int nresults = thread.GetTop();
			if (nresults > 0)
			{
				thread.XMove(lua, nresults);
			}

			return nresults;
		}
		else if (status == LuaStatus.Yield)
		{
			if (threadData.HasValue)
			{
				Script script = GetScriptInstance(lua);
				lua.PushValue(LuaState.UpValIndex(1));
				int threadRef = lua.Ref();
				TrackThreadReference(script, threadRef);
				_ = HandleYieldTaskAsync(thread, threadData.Value.Task, threadRef, script);
				return 0;
			}
			else
			{
				int nresults = thread.GetTop();
				if (nresults > 0)
				{
					thread.XMove(lua, nresults);
				}

				return nresults;
			}
		}
		else
		{
			if (thread.IsString(-1))
				return lua.Error(thread.ToString(-1)!);

			thread.XMove(lua, 1);
			return lua.Error();
		}
	}

	private static LuaStatus ResumeThreadDirect(LuaState thread, LuaState from, int narg, out ThreadData? threadData)
	{
		LuaStatus status = thread.Resume(from, narg);

		if (status == LuaStatus.Yield)
		{
			threadData = GetThreadData(thread);
		}
		else
		{
			threadData = null;
		}

		return status;
	}

	private static async Task HandleYieldTaskAsync(LuaState thread, Task<int> initialTask, int threadRef, Script script)
	{
		try
		{
			int narg = await initialTask;
			if (script.ShouldContinue && !thread.IsThreadReset())
				await ResumeThread(thread, null, narg, false, threadIsRooted: true);
		}
		finally
		{
			ReleaseThreadReference(script, threadRef);
		}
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

	public static void SetYieldTask(LuaState state, Task<int> tsk)
	{
		ThreadData thread = GetThreadData(state, true) ?? new();
		thread.Task = tsk;
		SetThreadData(state, thread);
	}

	public static void SetYieldTaskSource(LuaState state, TaskCompletionSource<int> tsk)
	{
		ThreadData thread = GetThreadData(state, true) ?? new();
		thread.TaskSource = tsk;
		thread.Task = tsk.Task;
		SetThreadData(state, thread);
	}

	public static TaskCompletionSource<int>? GetYieldTaskSource(LuaState state)
	{
		ThreadData? thread = GetThreadData(state, false);
		if (thread == null) return null;
		return thread.Value.TaskSource;
	}

	private static void SetThreadData(LuaState state, ThreadData threadData)
	{
		GCHandle handle = GCHandle.Alloc(threadData);
		IntPtr ptr = GCHandle.ToIntPtr(handle);
		state.SetThreadData(ptr);
	}

	private static ThreadData? GetThreadData(LuaState state, bool freeHandle = true)
	{
		IntPtr ptr = state.GetThreadData();
		if (ptr == IntPtr.Zero)
			return null;

		GCHandle handle = GCHandle.FromIntPtr(ptr);
		ThreadData task = (ThreadData)handle.Target!;
		if (freeHandle)
		{
			handle.Free();
		}

		state.SetThreadData(IntPtr.Zero);

		return task;
	}

	// Generated accessors retain the property's static type, so common values can cross
	// the VM boundary without boxing. Dynamic values still use the object overload.
	internal void PushValueToLua(LuaState state, double value) => state.PushNumber(value);
	internal void PushValueToLua(LuaState state, bool value) => state.PushBoolean(value);
	internal void PushValueToLua(LuaState state, Vector3 value) => state.PushVector(value);
	internal void PushValueToLua(LuaState state, Vector2 value) => PushInline(state, Vector2Tag, value, typeof(PTVector2));
	internal void PushValueToLua(LuaState state, Color value) => PushInline(state, ColorTag, value, typeof(PTColor));
	internal void PushValueToLua(LuaState state, Quaternion value) => PushInline(state, QuaternionTag, value, typeof(PTQuaternion));
	internal void PushValueToLua(LuaState state, Aabb value) => PushInline(state, BoundsTag, value, typeof(PTBounds));

	internal T ReadProperty<T>(LuaState state, string name)
	{
		// Exact matches only. Keep the general conversion and nil checks for other inputs.
		if (typeof(T) == typeof(Vector3) && state.Type(3) == LuaType.Vector)
			return (T)(object)state.ToVector(3);
		if (typeof(T) == typeof(bool) && state.IsBoolean(3))
			return (T)(object)state.ToBoolean(3);
		if (typeof(T) == typeof(double) && state.IsNumber(3))
			return (T)(object)state.ToNumber(3);
		if (typeof(T) == typeof(float) && state.IsNumber(3))
			return (T)(object)(float)state.ToNumber(3);
		if (typeof(T) == typeof(int) && state.IsNumber(3))
			return (T)(object)(int)state.ToNumber(3);
		if (typeof(T) == typeof(long) && state.IsNumber(3))
			return (T)(object)(long)state.ToNumber(3);
		if (typeof(T) == typeof(uint) && state.IsNumber(3))
			return (T)(object)(uint)state.ToNumber(3);

		IntPtr data;
		if (typeof(T) == typeof(Vector2) && (data = state.ToUserDataTagged(3, Vector2Tag)) != IntPtr.Zero)
			return (T)(object)ReadInline<Vector2>(data);
		if (typeof(T) == typeof(Color) && (data = state.ToUserDataTagged(3, ColorTag)) != IntPtr.Zero)
			return (T)(object)ReadInline<Color>(data);
		if (typeof(T) == typeof(Quaternion) && (data = state.ToUserDataTagged(3, QuaternionTag)) != IntPtr.Zero)
			return (T)(object)ReadInline<Quaternion>(data);
		if (typeof(T) == typeof(Aabb) && (data = state.ToUserDataTagged(3, BoundsTag)) != IntPtr.Zero)
			return (T)(object)ReadInline<Aabb>(data);

		return (T)ReadProperty(state, typeof(T), name)!;
	}

	internal object? ReadProperty(LuaState state, Type type, string name)
	{
		object? value = ScriptService.ConvertToPropertyType(LuaToObject(state, 3, getAsFunction: true), type);
		if (value == null && type.IsValueType && Nullable.GetUnderlyingType(type) == null)
			throw new Exception("member " + name + " cannot be assigned to nil.");
		return value;
	}

	public void PushValueToLua(LuaState state, object? value)
	{
		if (value == null)
		{
			state.PushNil();
			return;
		}

		if (value is NetworkedObject networked)
		{
			PushCSClassInternal(state, networked);
			return;
		}

		if (value is double number)
		{
			state.PushNumber(number);
			return;
		}

		if (TryPushValueType(state, value))
		{
			return;
		}

		if (value.GetType().IsEnum) // Handle enums
		{
			PushEnum(state, value.GetType(), Convert.ToInt32(value));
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
			case object?[] items:
				state.NewTable(items.Length);
				for (int i = 0; i < items.Length; i++)
				{
					PushValueToLua(state, items[i]);
					state.RawSetInteger(-2, i + 1);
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

	internal object? LuaToObjectInternal(LuaState state, int index, bool convertToGD = true, bool getAsFunction = false, HashSet<IntPtr> visitedTables = null!)
	{
		LuaType type = state.Type(index);
		if (type == LuaType.Number) return state.ToNumber(index);
		if (type == LuaType.String) return state.ToString(index);
		if (type == LuaType.Boolean) return ScriptInterfaceInvokers.BoxBoolean(state.ToBoolean(index));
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

			state.PushValue(index);
			int funcRef = state.Ref();
			script.LuauFunctionReferences.Add(funcRef);

			LuaState mainState = script.LuauState ?? throw new Exception("INTERNAL BUG: No main thread");

			PTFunction del = new(async (args) =>
			{
				if (!mainState.IsAlive) return [];

				LuaState co;
				int coRef;

				lock (mainState)
				{
					mainState.GetRef(funcRef);
					(co, coRef) = PrepareCall(script, mainState, args);
				}

				try
				{
					await ResumeThread(co, null, args.Length, true, threadIsRooted: true);
					int top = co.GetTop();
					if (top == 0) return [];
					object?[] results = new object?[top];
					for (int i = 0; i < top; i++) results[i] = LuaToObject(co, i + 1);
					return results;
				}
				finally
				{
					ReturnThread(script, co, coRef);
				}
			})
			{
				LangProvider = this
			};

			return del;
		}
		else if (type == LuaType.Function && !getAsFunction) // PTCallback
		{
			IntPtr funcPtr = state.ToPointer(index);
			if (_ptrToCallback.TryGetValue(funcPtr, out PTCallbackData cached))
			{
				return cached.Callback;
			}

			Script script = GetScriptInstance(state);

			state.PushValue(index);
			int funcRef = state.Ref();

			LuaState mainState = script.LuauState ?? throw new Exception("INTERNAL BUG: No main thread");

			PTCallbackData data = new()
			{
				RefID = funcRef,
				FuncPtr = funcPtr,
				State = mainState
			};

			async void InvokeCallback(object?[]? args, object? single)
			{
				if (data.Released || !mainState.IsAlive) return;

				LuaState co;
				int coRef;

				lock (mainState)
				{
					mainState.GetRef(funcRef);
					(co, coRef) = PrepareCall(script, mainState, args, single: single);
				}

				try
				{
					await ResumeThread(co, null, args?.Length ?? 1, threadIsRooted: true);
				}
				finally
				{
					ReturnThread(script, co, coRef);
				}
			}

			PTCallback del = new(args => InvokeCallback(args, null))
			{
				LangProvider = this,
				FromScript = script,
				SingleAction = arg => InvokeCallback(null, arg)
			};

			data.Callback = del;

			_ptrToCallback[funcPtr] = data;
			_callbackToPtr[del] = funcPtr;
			script.LuauFunctionPointers.Add(funcPtr);

			return del;
		}
		else if (type == LuaType.Table)
		{
			return ReadTable(state, index, convertToGD, visitedTables ?? []);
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

	private object? ReadTable(LuaState state, int index, bool convertToGD, HashSet<IntPtr> visited)
	{
		IntPtr table = state.ToPointer(index);
		if (!visited.Add(table)) return null;

		int top = state.GetTop();
		int tableIndex = state.AbsIndex(index);
		try
		{
			// A dense array can go straight into its result buffer. The VM length is
			// only a hint: holes, non-integer keys and mixed tables are all legal.
			object?[] prefix = [];
			int prefixLength = 0;
			Dictionary<int, object?>? sparse = null;
			Dictionary<object, object?>? fields = null;
			int maxIndex = 0;
			state.PushNil();
			while (state.Next(tableIndex))
			{
				if (state.IsNumber(-2))
				{
					double n = state.ToNumber(-2);
					int key = (int)n;
					if (key >= 1 && Math.Abs(n - key) < 1e-10)
					{
						object? value = LuaToObjectInternal(state, -1, convertToGD, false, visited);
						if (key == 1 && maxIndex == 0)
						{
							// Bound speculative allocation for mixed tables with large numeric keys.
							prefix = new object?[Math.Min(state.ObjLen(tableIndex), 8192)];
						}
						if (sparse == null && key == prefixLength + 1 && key <= prefix.Length)
							prefix[prefixLength++] = value;
						else
							(sparse ??= [])[key] = value;
						maxIndex = Math.Max(maxIndex, key);
						state.Pop(1);
						continue;
					}
				}

				object field = LuaToObjectInternal(state, -2, convertToGD, false, visited) ?? "";
				(fields ??= [])[field] = LuaToObjectInternal(state, -1, convertToGD, false, visited);
				state.Pop(1);
			}

			if (maxIndex == 0) return fields ?? new Dictionary<object, object?>();
			if (fields == null)
			{
				if (prefix.Length != maxIndex) Array.Resize(ref prefix, maxIndex);
				if (sparse != null)
					foreach ((int key, object? value) in sparse) prefix[key - 1] = value;
				return prefix;
			}

			// Preserve the existing numeric-then-named enumeration order for mixed tables.
			Dictionary<object, object?> result = new(prefixLength + (sparse?.Count ?? 0) + fields.Count);
			for (int i = 0; i < prefixLength; i++) result[i + 1] = prefix[i];
			if (sparse != null)
				foreach ((int key, object? value) in sparse) result[key] = value;
			foreach ((object key, object? value) in fields) result[key] = value;
			return result;
		}
		catch
		{
			state.SetTop(top);
			throw;
		}
		finally
		{
			visited.Remove(table);
		}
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
		if (_cloneTableRef is not int clone)
		{
			BuildEnumTable(lua, specifyType);
			return;
		}

		// Enum values already have stable per-VM identities. Keep the template private
		// and clone only its mutable table, including for the first script.
		if (!_enumTableRefs.TryGetValue(specifyType, out int table))
		{
			BuildEnumTable(lua, specifyType);
			table = lua.Ref();
			_enumTableRefs.Add(specifyType, table);
		}
		lua.GetRef(clone);
		lua.GetRef(table);
		lua.Call(1, 1);
	}

	private void BuildEnumTable(LuaState lua, Type specifyType)
	{
		string[] names = Enum.GetNames(specifyType);
		lua.NewTable(0, names.Length);
		foreach (string item in names)
		{
			object value = Enum.Parse(specifyType, item);
			int v = Convert.ToInt32(value);

			PushEnum(lua, specifyType, v);
			lua.SetField(-2, item);
		}
	}

	private static void GarbageCollect(IntPtr ud)
	{
		IntPtr handlePtr = Marshal.ReadIntPtr(ud);
		if (handlePtr == IntPtr.Zero) return;

		GCHandle handle = GCHandle.FromIntPtr(handlePtr);
		if (handle.IsAllocated)
			handle.Free();
	}

	private void PushEnumMetatable(LuaState lua, Type type)
	{
		// doubles as both the metatable AND the value cache for the enum

		if (_enumMetatableRefs.TryGetValue(type, out int metatableRef))
		{
			lua.GetRef(metatableRef);
			return;
		}

		CreateEnumMetatable(lua, type);
	}

	private void CreateEnumMetatable(LuaState lua, Type type)
	{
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

			PushNewUserdata(lua, value);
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

		if (obj is not NetworkedObject && TryPushValueType(lua, obj))
			return;

		object objKey = (object?)obj ?? specifyType!;
		Type type = specifyType ?? obj!.GetType();
		bool isValueType = obj is not NetworkedObject && (type.IsValueType || (obj != null ? obj is IScriptGDObject : typeof(IScriptGDObject).IsAssignableFrom(type)));

		if (!isValueType)
		{
			// Non-value types, check weak cache
			int regKey = GetRegKeyFromObj(objKey);
			if (GetFromWeakCache(lua, regKey))
				return;

			PushNewUserdata(lua, objKey);
			ApplyMetatable(lua, type);
			SetInWeakCache(lua, regKey);
		}
		else
		{
			// Value types, push fresh userdata but reuse metatable
			PushNewUserdata(lua, objKey);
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
		*(T*)lua.NewUserDataTagged((UIntPtr)sizeof(T), tag) = value;

		int metatableRef = _inlineMetatableRefs[tag];
		if (metatableRef == 0)
		{
			ApplyMetatable(lua, type);
			_inlineMetatableRefs[tag] = _metatableRefs[type];
			return;
		}

		lua.GetRef(metatableRef);
		lua.SetMetaTable(-2);
	}

	private static unsafe T ReadInline<T>(IntPtr ptr) where T : unmanaged
	{
		return *(T*)ptr;
	}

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

	private static void PushNewUserdata(LuaState lua, object objKey)
	{
		GCHandle handle = GCHandle.Alloc(objKey);
		IntPtr handlePtr = GCHandle.ToIntPtr(handle);
		IntPtr userdataPtr = lua.NewUserDataDTor((UIntPtr)IntPtr.Size, _userdataDtor);
		Marshal.WriteIntPtr(userdataPtr, handlePtr);
	}

	private void ApplyMetatable(LuaState lua, [DynamicallyAccessedMembers(DynamicallyAccessedTypes)] Type type)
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

		lua.SetMetaTable(-2);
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
		if (_callbackToPtr.TryGetValue(action, out IntPtr funcPtr) && _ptrToCallback.TryGetValue(funcPtr, out PTCallbackData callbackData))
		{
			callbackData.Released = true;
			callbackData.State.Unref(callbackData.RefID);
			_ptrToCallback.Remove(callbackData.FuncPtr);
			_callbackToPtr.Remove(action);
			callbackData.Callback.FromScript?.LuauFunctionPointers.Remove(callbackData.FuncPtr);
		}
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
		if (ReferenceEquals(Singleton, this))
			Singleton = null!;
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

	private sealed class PTCallbackData
	{
		public int RefID { get; set; }
		public IntPtr FuncPtr { get; set; }
		public PTCallback Callback { get; set; } = null!;
		public LuaState State { get; set; } = null!;
		public bool Released { get; set; }
	}

	private struct ThreadData
	{
		public Task<int> Task { get; set; }
		public TaskCompletionSource<int> TaskSource { get; set; }
	}

}
