// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Datamodel;
using Polytoria.Datamodel.Data;
using Polytoria.Datamodel.Services;
using Polytoria.Scripting.Datatypes;
using Polytoria.Shared;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Script = Polytoria.Datamodel.Script;

namespace Polytoria.Scripting.Luau;

public class LuaMetatable : LuaObject
{
	private const string VectorPrelude = """
		local magnitude = vector.magnitude
		local dot = vector.dot
		local cross = vector.cross
		local create = vector.create
		local atan2 = math.atan2
		local floor = math.floor
		local zero = create(0, 0, 0)

		local function f32(x)
			return create(x, 0, 0).x
		end

		local epsilon = f32(1e-06)

		local function normalize(v)
			local m = magnitude(v)
			if m == 0 then
				return zero
			end
			return v / m
		end

		local function angle(a, b)
			return f32(atan2(magnitude(cross(a, b)), dot(a, b)))
		end

		local function lerp(a, b, t)
			return a + (b - a) * t
		end

		local function round(x)
			local r = floor(x + 0.5)
			if r - x == 0.5 and r % 2 ~= 0 then
				r -= 1
			end
			if r == 0 and (x < 0 or 1 / x < 0) then
				return -0.0
			end
			return r
		end

		local index = ...

		local methods = {
			Dot = dot,
			Cross = cross,
			Floor = vector.floor,
			Ceil = vector.ceil,
			Abs = vector.abs,
			Sign = vector.sign,
			Min = vector.min,
			Max = vector.max,
			Normalize = normalize,
			Lerp = lerp,
			Reflect = function(v, normal)
				return normal * (2 * dot(v, normal)) - v
			end,
			Distance = function(a, b)
				return magnitude(b - a)
			end,
			SqrDistance = function(a, b)
				local d = b - a
				return dot(d, d)
			end,
			Angle = angle,
			SignedAngle = function(from, to, axis)
				local unsigned = angle(from, to)
				if dot(cross(from, to), axis) < 0 then
					return -unsigned
				end
				return unsigned
			end,
			MoveTowards = function(current, target, maxDistanceDelta)
				local delta = f32(maxDistanceDelta)
				local vd = target - current
				local len = magnitude(vd)
				if len <= delta or len < epsilon then
					return target
				end
				return current + vd / len * delta
			end,
			Project = function(v, onNormal)
				return onNormal * f32(dot(v, onNormal) / dot(onNormal, onNormal))
			end,
			ProjectOnPlane = function(v, planeNormal)
				local n = normalize(planeNormal)
				return v - n * dot(v, n)
			end,
			Round = function(v)
				return create(round(v.x), round(v.y), round(v.z))
			end,
			LimitLength = function(v, length)
				length = f32(length)
				local l = magnitude(v)
				if l > 0 and length < l then
					return v / l * length
				end
				return v
			end,
		}

		return function(v, key)
			if key == "Magnitude" then
				return magnitude(v)
			elseif key == "Normalized" then
				return normalize(v)
			elseif key == "SqrMagnitude" then
				return dot(v, v)
			end
			return methods[key] or index(v, key)
		end, methods
		""";

	private static readonly Dictionary<PropertyInfo, PropertyAccessData> _propertyAccessCache = [];
	private static readonly Dictionary<MethodInfo, MethodInvocationData> _methodInvocationCache = [];
	private static readonly MemberEntry _missingMember = new() { Methods = ScriptService.MethodsCacheData.None, Overloads = new([]) };

	private readonly Dictionary<(string, bool), int> _staticFunctionRefs = [];
	private MemberEntry?[] _members = [];
	private MemberEntry?[] _legacyMembers = [];
	private readonly Dictionary<(string, bool), MemberEntry> _namedMembers = [];
	private bool? _isInstantiable;

	public LuaState Lua = null!;
	[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicMethods)]
	public Type TargetType = null!;
	public LuauProvider LangProvider = null!;

	public bool HasCustomIndex = false;
	public bool HasCustomNewIndex = false;
	public bool HasToString = false;
	public bool HasCustomNameCall = false;

	/// <param name="script">The script of the calling thread, which isn't always the one that looked up the method.</param>
	private async Task<int> AsyncExec(Script script, bool compatibility, object? targetObject, LuaState state, MethodInfo targetMethod, Func<object?, object?[], object?>? invoker, object?[] args)
	{
		CancellationToken stopToken = script.LuauStopToken;
		object? invokeResult;
		try
		{
			invokeResult = compatibility
				? targetMethod.Invoke(targetObject, args)
				: (invoker ?? throw new InvalidOperationException($"{targetMethod.Name} has no generated invoker"))(targetObject, args);
		}
		catch (Exception ex)
		{
			throw ex.InnerException ?? ex;
		}

		if (invokeResult is not Task task)
			return 0;

		await task.WaitAsync(stopToken);

		if (targetMethod.ReturnType == typeof(Task) || !LuauProvider.CanResume(script, state))
			return 0;

		if (task is Task<object?[]> objectArrayTask)
		{
			foreach (object? r in objectArrayTask.Result)
			{
				LangProvider.PushValueToLua(state, r);
			}
			return objectArrayTask.Result.Length;
		}

		LangProvider.PushValueToLua(state, task switch
		{
			Task<int> intTask => intTask.Result,
			Task<string> stringTask => stringTask.Result,
			Task<bool> boolTask => boolTask.Result,
			Task<object> objectTask => objectTask.Result,
			Task<Instance> instanceTask => instanceTask.Result,
			Task<NetworkedObject> netObjTask => netObjTask.Result,
			Task<Clothing> clothingTask => clothingTask.Result,
			Task<Accessory> accessoryTask => accessoryTask.Result,
			Task<Tool> toolTask => toolTask.Result,
			Task<HttpResponseData> responseTask => responseTask.Result,
			Task<byte[]> byteArrayTask => byteArrayTask.Result,
			_ => throw new NotSupportedException($"INTERNAL BUG: Task type {task.GetType()} is not supported in AOT")
		});
		return 1;
	}

	public virtual int Index(IntPtr L)
	{
		LuaState state = LuaState.FromIntPtr(L);
		Script script = LuauProvider.GetScriptInstance(state);

		object? targetObject = LangProvider.LuaToObject(state, 1, false);

		if (IsThisInvalid(targetObject))
		{
			state.PushNil();
			return 1;
		}

		string? key = null;
		int atom = -1;

		if (targetObject is Instance instance)
		{
			LuaType t = state.Type(2);

			// Index child
			Instance? child = null;

			if (t == LuaType.String)
			{
				string? indexK = key = state.ToAtomString(2, out atom);

				if (indexK != null)
				{
					if (script.Compatibility)
					{
						child = instance.LegacyFindChild(indexK);
					}
					else
					{
						child = instance.FindChild(indexK);
					}
				}
			}
			else if (t == LuaType.Number)
			{
				int indexK = (int)state.ToNumber(2) - 1;
				child = instance.FindChildByIndex(indexK);
			}

			if (child != null)
			{
				LangProvider.PushValueToLua(state, child);
				return 1;
			}
		}

		// stack[1] = table
		// stack[2] = key
		key ??= state.ToAtomString(2, out atom);

		if (key == null) { return 0; }

		// Handle Object.New for NetworkedObjects
		if (key == "New")
		{
			if (_isInstantiable ??= TargetType.IsDefined(typeof(InstantiableAttribute)))
			{
				if (TryPushStaticFunction(state, key, script.Compatibility))
					return 1;

				int newFunc(IntPtr L)
				{
					LuaState state = LuaState.FromIntPtr(L);
					Script script = LuauProvider.GetScriptInstance(state);
					NetworkedObject? parentTo = null;
					object? parentObj = LangProvider.LuaToObject(state, 1);

					if (parentObj is NetworkedObject p)
					{
						parentTo = p;
					}

					LangProvider.PushValueToLua(state, NetworkedObject.NewFromScript(script, TargetType.Name, parentTo));
					return 1;
				}

				int safeNewFunc(IntPtr L)
				{
					Exception? caughtException;

					try
					{
						return newFunc(L);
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

				return PushStaticFunction(state, key, script.Compatibility, safeNewFunc);
			}
		}

		MemberEntry member = GetMember(key, atom, script.Compatibility);
		PropertyInfo? prop = member.Property;
		ScriptService.MethodsCacheData methodInfos = member.Methods;
		MethodInfo? method = methodInfos.Methods.Length > 0 ? methodInfos.Methods[0] : null;

		if (method != null && member.HandlesLuaState)
		{
			return (int)method.Invoke(targetObject, [state])!;
		}

		if (prop != null)
		{
			PropertyAccessData accessData = member.Access;
			if (accessData.Permissions != ScriptPermissionFlags.None &&
				!script.PermissionFlags.HasFlag(accessData.Permissions))
			{
				throw new UnauthorizedAccessException("script does not have permission to access the specified property (" + key + ")");
			}

			if (accessData.ObsoleteMessage != null)
			{
				PT.PrintWarn($"{prop.Name} is obsolete. {accessData.ObsoleteMessage}");
			}

			if (script.Compatibility)
				LangProvider.PushValueToLua(state, prop.GetValue(targetObject));
			else
				(accessData.Accessor ?? throw new InvalidOperationException($"{prop.Name} has no generated getter")).Push(LangProvider, state, targetObject!);

			return 1;
		}
		else if (method != null)
		{
			bool isStatic = targetObject == null;
			if (isStatic && TryPushStaticFunction(state, key, script.Compatibility))
				return 1;

			LuaFunction func = NewMethodFunction(key, member, targetObject, script);

			if (isStatic)
				return PushStaticFunction(state, key, script.Compatibility, func);

			state.PushCFunction(func, key);
			return 1;
		}
		else if (targetObject is Script scriptref && targetObject.GetType() == script.GetType()
			&& scriptref.Ran && scriptref.LuauMainThread != null && scriptref.ShouldContinue)
		{
			// Call/Retrieve other script's globals
			LuaState targetState = scriptref.LuauMainThread;
			targetState.GetGlobal(key);

			targetState.XMove(state, 1);
			return 1;
		}

		state.PushNil();
		return 1;
	}

	public virtual int NewIndex(IntPtr L)
	{
		LuaState state = LuaState.FromIntPtr(L);

		if (state.Type(1) == LuaType.Vector)
		{
			throw new InvalidOperationException("Vector3 is read-only, create a new one with Vector3.New(...)");
		}

		Script script = LuauProvider.GetScriptInstance(state);

		object? targetObject = LangProvider.LuaToObject(state, 1, false);

		if (IsThisInvalid(targetObject))
		{
			state.PushNil();
			return 1;
		}

		string? key = state.ToAtomString(2, out int atom);

		if (key == null) { return 0; }

		MemberEntry member = GetMember(key, atom, script.Compatibility);
		PropertyInfo? prop = member.Property;

		if (prop != null && member.CanWrite)
		{
			if (member.HasSetter)
			{
				ScriptPropertyAccessor? accessor = member.Access.Accessor;

				// Values that already have the right type don't need a conversion
				if (!script.Compatibility && accessor?.TrySet(state, 3, targetObject!) == true)
				{
					LuauProvider.WriteBackInline(state, 1, targetObject);
					return 0;
				}

				// Read value
				object? propSetTo = LangProvider.LuaToObject(state, 3, getAsFunction: true);
				object? convertedValue = ScriptService.ConvertToPropertyType(propSetTo, prop.PropertyType);

				if (convertedValue == null && !IsNullableType(prop.PropertyType))
				{
					throw new Exception("member " + prop.Name + " cannot be assigned to nil.");
				}

				if (script.Compatibility)
				{
					prop.SetValue(targetObject, convertedValue);
				}
				else
				{
					if (accessor is not { CanSet: true })
					{
						throw new Exception("member " + prop.Name + " cannot be assigned to.");
					}
					accessor.Set(targetObject!, convertedValue);
				}
				LuauProvider.WriteBackInline(state, 1, targetObject);
				return 0;
			}
			else
			{
				throw new Exception("member " + prop.Name + " cannot be assigned to.");
			}
		}
		else
		{
			if (targetObject is Script scriptref && targetObject.GetType() == script.GetType()
				&& scriptref.Ran && scriptref.LuauMainThread != null && scriptref.ShouldContinue)
			{
				// Set other script's globals
				LuaState targetState = scriptref.LuauMainThread;

				state.PushValue(3);
				state.XMove(targetState, 1);
				targetState.SetSafeEnv(LuaState.LUA_GLOBALSINDEX, 0);
				targetState.SetGlobal(key);
			}
			else if (!script.Compatibility)
			{
				throw new Exception("member " + key + " doesn't exist");
			}
			else
			{
				GD.PushWarning("member " + key + " doesn't exist");
			}
			return 0;
		}
	}

	public virtual int NameCall(IntPtr L)
	{
		LuaState state = LuaState.FromIntPtr(L);
		Script script = LuauProvider.GetScriptInstance(state);

		string? key = state.GetNameCallAtom(out int atom);
		bool isFallback = string.IsNullOrEmpty(key);

		if (isFallback)
		{
			// Fallback for edge cases where __namecall is invoked manually
			key = state.ToAtomString(2, out atom);
		}

		if (key == null) { throw new InvalidOperationException($"namecall key is null"); }

		object? targetObject = LangProvider.LuaToObject(state, 1, false);

		if (IsThisInvalid(targetObject))
		{
			state.PushNil();
			return 1;
		}

		MemberEntry member = GetMember(key, atom, script.Compatibility);
		ScriptService.MethodsCacheData methodInfos = member.Methods;

		if (methodInfos.Methods.Length == 0)
		{
			throw new InvalidOperationException($"target method doesn't exist ({key})");
		}

		// Process arguments
		int top = state.GetTop();
		int firstArgument = isFallback ? 3 : 2;

		int argumentCount = Math.Max(0, top - firstArgument + 1) + (methodInfos.SemiStatic ? 1 : 0);
		object?[] args = new object?[argumentCount];
		int argumentIndex = 0;

		// Push self if function is semi-static.
		if (methodInfos.SemiStatic)
		{
			args[argumentIndex++] = LangProvider.LuaToObject(state, 1, methodInfos.ConvertParamsToGD, methodInfos.GetParamsAsFunction);
		}

		for (int i = firstArgument; i <= top; i++)
		{
			args[argumentIndex++] = ReadArgument(state, i, targetObject, methodInfos);
		}

		return ProcessMethod(state, script, member.Overloads, targetObject, key, args);
	}

	private object? ReadArgument(LuaState state, int index, object? targetObject, in ScriptService.MethodsCacheData methodInfos)
	{
		return targetObject is PTSignal
			? LangProvider.LuaToSignalArgument(state, index)
			: LangProvider.LuaToObject(state, index, methodInfos.ConvertParamsToGD, methodInfos.GetParamsAsFunction);
	}

	public int IndexWrapper(IntPtr L)
	{
		Exception? caughtException;
		try
		{
			return Index(L);
		}
		catch (Exception ex)
		{
			caughtException = ex;
		}

		if (caughtException != null)
		{
			LuaState state = LuaState.FromIntPtr(L);
			if (Globals.IsBetaBuild)
			{
				return state.Error(caughtException.InnerException?.ToString() ?? caughtException.ToString());
			}
			else
			{
				return state.Error(caughtException.InnerException?.Message ?? caughtException.Message);
			}
		}

		return 0;
	}

	public int NewIndexWrapper(IntPtr L)
	{
		Exception? caughtException;
		try
		{
			return NewIndex(L);
		}
		catch (Exception ex)
		{
			caughtException = ex;
		}

		if (caughtException != null)
		{
			LuaState state = LuaState.FromIntPtr(L);
			if (Globals.IsBetaBuild)
			{
				return state.Error(caughtException.InnerException?.ToString() ?? caughtException.ToString());
			}
			else
			{
				return state.Error(caughtException.InnerException?.Message ?? caughtException.Message);
			}
		}

		return 0;
	}

	public int NameCallWrapper(IntPtr L)
	{
		Exception? caughtException;
		try
		{
			return NameCall(L);
		}
		catch (Exception ex)
		{
			caughtException = ex;
		}

		if (caughtException != null)
		{
			LuaState state = LuaState.FromIntPtr(L);
			if (Globals.IsBetaBuild)
			{
				return state.Error(caughtException.InnerException?.ToString() ?? caughtException.ToString());
			}
			else
			{
				return state.Error(caughtException.InnerException?.Message ?? caughtException.Message);
			}
		}

		return 0;
	}

	public virtual void RegisterMetamethods()
	{
		var grouped = ScriptService.GetMetamethods(TargetType)
			.GroupBy(x => x.Attribute.Metamethod);

		foreach (var group in grouped)
		{
			var attr = group.First().Attribute;
			var methods = group.Select(x => x.Method).ToArray();
			var stateInvoker = ScriptInterfaceInvokers.TryGetInvoker(methods[0]);
			OverloadSet overloads = new(methods);

			HandlesLuaStateAttribute? handleLuaState = methods[0].GetCustomAttribute<HandlesLuaStateAttribute>();

			string indexer = attr.Metamethod switch
			{
				ScriptObjectMetamethod.Add => "__add",
				ScriptObjectMetamethod.Sub => "__sub",
				ScriptObjectMetamethod.Call => "__call",
				ScriptObjectMetamethod.Concat => "__concat",
				ScriptObjectMetamethod.Div => "__div",
				ScriptObjectMetamethod.Eq => "__eq",
				ScriptObjectMetamethod.Iter => "__iter",
				ScriptObjectMetamethod.Le => "__le",
				ScriptObjectMetamethod.Len => "__len",
				ScriptObjectMetamethod.Lt => "__lt",
				ScriptObjectMetamethod.Mod => "__mod",
				ScriptObjectMetamethod.Mul => "__mul",
				ScriptObjectMetamethod.Pow => "__pow",
				ScriptObjectMetamethod.ToString => "__tostring",
				ScriptObjectMetamethod.Unm => "__unm",
				ScriptObjectMetamethod.Index => "__index",
				ScriptObjectMetamethod.NewIndex => "__newindex",
				_ => ""
			};

			// Allow nil in argument on some metamethods
			// Some callers incorrectly pass nil to metamethods, unsupporting metamethods will have nil stripped from their argument list.
			bool allowNilInArg = attr.Metamethod is
				ScriptObjectMetamethod.Call or
				ScriptObjectMetamethod.Index or
				ScriptObjectMetamethod.NewIndex or
				ScriptObjectMetamethod.Iter;

			if (attr.Metamethod == ScriptObjectMetamethod.Index)
			{
				HasCustomIndex = true;
			}
			else if (attr.Metamethod == ScriptObjectMetamethod.NewIndex)
			{
				HasCustomNewIndex = true;
			}
			else if (attr.Metamethod == ScriptObjectMetamethod.ToString)
			{
				HasToString = true;
			}

			// Metamethod implementation
			int metamethodFunc(IntPtr L)
			{
				LuaState state = LuaState.FromIntPtr(L);

				object? targetObject = LangProvider.LuaToObject(state, 1, false);

				if (handleLuaState != null)
				{
					return (int)(stateInvoker != null ? stateInvoker(targetObject, [state]) : methods[0].Invoke(targetObject, [state]))!;
				}

				int additional = 0;

				if (attr.Metamethod == ScriptObjectMetamethod.Index || attr.Metamethod == ScriptObjectMetamethod.NewIndex)
				{
					additional = 1;
				}

				int argsCount = state.GetTop() - additional;

				object? val;

				// Ignore for equals in-case of deletion
				if (IsThisInvalid(targetObject) && attr.Metamethod != ScriptObjectMetamethod.Eq)
				{
					state.PushNil();
					return 1;
				}

				object?[] args = new object?[argsCount];
				int argIndex = 0;
				for (int i = 0; i < argsCount; i++)
				{
					int index = i + 1 + additional;
					var v = index == 1 && !attr.ConvertParamsToGD ? targetObject : LangProvider.LuaToObject(state, index, attr.ConvertParamsToGD);
					if (v != null || allowNilInArg)
						args[argIndex++] = v;
				}

				if (argIndex != args.Length)
				{
					if (attr.Metamethod is ScriptObjectMetamethod.Add or ScriptObjectMetamethod.Sub or ScriptObjectMetamethod.Mul or
						ScriptObjectMetamethod.Div or ScriptObjectMetamethod.Mod or ScriptObjectMetamethod.Pow)
					{
						throw new InvalidOperationException("attempt to perform arithmetic on a nil value");
					}
					if (attr.Metamethod is ScriptObjectMetamethod.Lt or ScriptObjectMetamethod.Le)
					{
						throw new InvalidOperationException("attempt to compare with a nil value");
					}
					Array.Resize(ref args, argIndex);
				}

				MethodInvocationData invocation = overloads.Resolve(args) ?? throw new Exception("couldn't find metamethod with matching overload");

				try
				{
					val = invocation.Invoker is { } invoker ? invoker(targetObject, args) : invocation.Method.Invoke(targetObject, args);

					// Handle __iter: push an iterator function, nil, nil
					if (attr.Metamethod is ScriptObjectMetamethod.Iter)
					{
						if (val is not IEnumerable enumerable)
						{
							state.PushNil();
							return 1;
						}

						IEnumerator enumerator = enumerable.GetEnumerator();

						int iteratorFunc(IntPtr iterL)
						{
							LuaState iterState = LuaState.FromIntPtr(iterL);

							if (!enumerator.MoveNext())
							{
								// Signal iteration end
								iterState.PushNil();
								return 1;
							}

							object current = enumerator.Current;

							// Unpack the tuple
							if (current is ITuple tuple && tuple.Length == 2)
							{
								LangProvider.PushValueToLua(iterState, tuple[0]);
								LangProvider.PushValueToLua(iterState, tuple[1]);
								return 2;
							}

							// Fallback: push the whole value
							LangProvider.PushValueToLua(iterState, current);
							return 1;
						}

						int safeIteratorFunc(IntPtr L)
						{
							Exception? caughtException;

							try
							{
								return iteratorFunc(L);
							}
							catch (Exception ex)
							{
								caughtException = ex;
							}

							if (caughtException != null)
							{
								LuaState state = LuaState.FromIntPtr(L);
								return state.Error(TargetType.Name + " metamethod error " + indexer + ": " + (caughtException.InnerException?.Message ?? caughtException.Message));
							}

							return 0;
						}

						// Push: iterator function, nil (state), nil (initial control value)
						state.PushCFunction(safeIteratorFunc, indexer + "_iter");
						state.PushNil();
						state.PushNil();
						return 3;
					}

					LangProvider.PushValueToLua(state, val);
					return 1;
				}
				catch (Exception ex)
				{
					PT.PrintErrV(ex.Message, " argn: ", args.Length);
					foreach (var item in args)
					{
						PT.PrintErrV(item, $" ({item?.GetType()})");
					}
					throw;
				}
			}

			int safeMetaMethodFunc(IntPtr L)
			{
				Exception? caughtException;

				try
				{
					return metamethodFunc(L);
				}
				catch (Exception ex)
				{
					caughtException = ex;
				}

				if (caughtException != null)
				{
					LuaState state = LuaState.FromIntPtr(L);
					return state.Error(TargetType.Name + " metamethod error " + indexer + ": " + (caughtException.InnerException?.Message ?? caughtException.Message));
				}

				return 0;
			}

			Lua.PushCFunction(safeMetaMethodFunc, indexer);

			Lua.SetField(-2, indexer);
		}

		if (TargetType == typeof(PTVector3))
		{
			Lua.SetSafeEnv(LuaState.LUA_GLOBALSINDEX, 1);
			Lua.Load("=Vector3", LuaState.Compile(VectorPrelude));
			Lua.PushCFunction(IndexWrapper, "__index");
			Lua.Call(1, 2);

			foreach (MethodInfo m in TargetType.GetMethods(BindingFlags.Public | BindingFlags.Static))
			{
				if (m.GetCustomAttribute<ScriptMethodAttribute>() is not { } attr)
					continue;

				string name = attr.MethodName ?? m.Name;
				Lua.GetField(-1, name);
				bool exists = !Lua.IsNil(-1);
				Lua.Pop(1);
				if (exists)
					continue;

				Lua.PushCFunction(NewMethodFunction(name, GetMember(name, -1, false), null, null), name);
				Lua.SetField(-2, name);
			}

			Lua.PushNil();
			while (Lua.Next(-2))
			{
				string name = Lua.ToString(-2)!;
				int funcRef = Lua.Ref();
				_staticFunctionRefs[(name, false)] = funcRef;
				_staticFunctionRefs[(name, true)] = funcRef;
			}
			Lua.Pop(1);

			Lua.SetField(-2, "__index");
			HasCustomIndex = true;
			HasCustomNameCall = true;
		}
	}

	public int ToString(IntPtr L)
	{
		LuaState state = LuaState.FromIntPtr(L);

		object? targetObject = LangProvider.LuaToObject(state, 1, false);

		if (targetObject != null)
		{
			state.PushString("<" + targetObject.GetType().Name + ">");
		}
		else
		{
			state.PushString("<null>");
		}

		return 1;
	}

	private static bool IsThisInvalid(object? targetObject)
	{
		if (targetObject is NetworkedObject netObj && netObj.IsDeleted)
		{
			return true;
		}
		return false;
	}

	private int ProcessMethod(LuaState state, Script script, OverloadSet overloads, object? targetObject, string key, object?[] args)
	{
		int argsCount = args.Length;

		MethodInvocationData? invocationData = overloads.Resolve(args);

		if (invocationData == null)
		{
			if (!script.Compatibility)
			{
				throw new InvalidOperationException("couldn't find method with matching overload (" + key + ")");
			}
			else
			{
				PT.PrintErr(script.LuaPath, " couldn't find method with matching overload (" + key + ")");
			}
			return 0;
		}

		MethodInfo targetMethod = invocationData.Method;
		bool methodIsStatic = targetMethod.IsStatic;

		if (targetObject == null && !methodIsStatic)
		{
			throw new Exception("attempt to call non static method on a static object (" + key + ")");
		}

		if (invocationData.Permissions != ScriptPermissionFlags.None &&
			!script.PermissionFlags.HasFlag(invocationData.Permissions))
		{
			throw new UnauthorizedAccessException("script does not have permission to call the specified method (" + targetMethod.Name + ")");
		}

		if (invocationData.ObsoleteMessage != null)
		{
			PT.PrintWarn($"{targetMethod.Name} is obsolete. {invocationData.ObsoleteMessage}");
		}

		// Prepare args array formatted for params
		Type[] parameterTypes = invocationData.ParameterTypes;
		int callerParamIndex = invocationData.CallerParamIndex;

		object?[] invokeArgs = new object?[parameterTypes.Length];

		if (invocationData.HasParams)
		{
			int fixedParamCount = parameterTypes.Length - 1;
			int paramsCount = Math.Max(0, argsCount - fixedParamCount);
			Type paramsElementType = parameterTypes[^1].GetElementType()!;

			// Convert fixed args
			for (int i = 0; i < fixedParamCount; i++)
				invokeArgs[i] = ScriptService.ConvertToPropertyType(args[i], parameterTypes[i]);

			// Convert params args
			object?[] paramsArray = new object?[paramsCount];
			for (int i = 0; i < paramsCount; i++)
				paramsArray[i] = ScriptService.ConvertToPropertyType(args[fixedParamCount + i], paramsElementType);

			invokeArgs[^1] = paramsArray;
		}
		else
		{
			// No params, just convert arguments
			int argIndex = 0;
			for (int i = 0; i < parameterTypes.Length; i++)
			{
				if (i == callerParamIndex)
					continue; // Skip the caller parameter

				if (argIndex < argsCount)
				{
					invokeArgs[i] = ScriptService.ConvertToPropertyType(args[argIndex], parameterTypes[i]);
					argIndex++;
				}
				else
				{
					invokeArgs[i] = invocationData.DefaultValues[i];
				}
			}
		}

		// Apply caller if ScriptingCallerAttribute is found
		if (callerParamIndex >= 0)
			invokeArgs[callerParamIndex] = script;

		if (invocationData.IsAsync)
		{
			Script threadScript = LuauProvider.GetScriptInstance(state);
			return LuauProvider.ReturnAsync(threadScript, state, AsyncExec(threadScript, script.Compatibility, targetObject, state, targetMethod, invocationData.Invoker, invokeArgs));
		}
		else
		{
			object? result = script.Compatibility
				? targetMethod.Invoke(targetObject, invokeArgs)
				: (invocationData.Invoker ?? throw new InvalidOperationException($"{targetMethod.Name} has no generated invoker"))(targetObject, invokeArgs);
			LangProvider.PushValueToLua(state, result);
			return 1;
		}
	}

	private static PropertyAccessData GetPropertyAccessData(PropertyInfo property)
	{
		if (_propertyAccessCache.TryGetValue(property, out PropertyAccessData cached))
			return cached;

		ScriptPropertyAttribute? scriptAttribute = property.GetCustomAttribute<ScriptPropertyAttribute>();
		Attributes.ObsoleteAttribute? obsoleteAttribute = property.GetCustomAttribute<Attributes.ObsoleteAttribute>();
		PropertyAccessData result = new(
			scriptAttribute?.Permissions ?? ScriptPermissionFlags.None,
			obsoleteAttribute?.Message,
			ScriptInterfaceInvokers.TryGetAccessor(property));
		_propertyAccessCache[property] = result;
		return result;
	}

	private static MethodInvocationData GetMethodInvocationData(MethodInfo method)
	{
		if (_methodInvocationCache.TryGetValue(method, out MethodInvocationData? cached))
			return cached;

		ParameterInfo[] parameters = method.GetParameters();
		ParameterInfo[] scriptParameters = [.. parameters.Where(p => !p.IsDefined(typeof(ScriptingCallerAttribute)))];
		bool hasParams = scriptParameters.Length > 0 && scriptParameters[^1].IsDefined(typeof(ParamArrayAttribute));
		ScriptMethodAttribute? scriptAttribute = method.GetCustomAttribute<ScriptMethodAttribute>();
		Attributes.ObsoleteAttribute? obsoleteAttribute = method.GetCustomAttribute<Attributes.ObsoleteAttribute>();
		MethodInvocationData result = new()
		{
			Method = method,
			ParameterTypes = Array.ConvertAll(parameters, p => p.ParameterType),
			DefaultValues = Array.ConvertAll(parameters, p => p.HasDefaultValue ? p.DefaultValue : null),
			CallerParamIndex = Array.FindIndex(parameters, p => p.IsDefined(typeof(ScriptingCallerAttribute))),
			ScriptParameterTypes = Array.ConvertAll(scriptParameters, p => p.ParameterType),
			HasParams = hasParams,
			// Parameters that accept null can be left out as well
			MinArguments = hasParams
				? scriptParameters.Length - 1
				: Array.FindLastIndex(scriptParameters, p => !p.HasDefaultValue && !IsNullableType(p.ParameterType)) + 1,
			Permissions = scriptAttribute?.Permissions ?? ScriptPermissionFlags.None,
			ObsoleteMessage = obsoleteAttribute?.Message,
			IsAsync = ScriptService.IsAsyncMethod(method),
			Invoker = ScriptInterfaceInvokers.TryGetInvoker(method),
		};
		_methodInvocationCache[method] = result;
		return result;
	}

	private static bool IsNullableType(Type type)
	{
		// Reference types are always nullable
		if (!type.IsValueType) return true;

		// Check for Nullable<T> (e.g. int?, float?)
		return Nullable.GetUnderlyingType(type) != null;
	}

	private LuaFunction NewMethodFunction(string key, MemberEntry member, object? targetObject, Script? script)
	{
		bool isStatic = targetObject == null;
		ScriptService.MethodsCacheData methodInfos = member.Methods;

		int methodFunc(IntPtr L)
		{
			LuaState state = LuaState.FromIntPtr(L);
			Script caller = isStatic ? LuauProvider.GetScriptInstance(state) : script!;

			int top = state.GetTop();
			if (methodInfos.Methods.Length == 0)
			{
				throw new InvalidOperationException("target method doesn't exist (" + key + ")");
			}

			object? firstArgument = null;
			bool skipFirstArgument = false;
			if (top > 0)
			{
				firstArgument = ReadArgument(state, 1, targetObject, methodInfos);
				skipFirstArgument = firstArgument == targetObject;
			}

			object?[] args = new object?[top - (skipFirstArgument ? 1 : 0)];
			int argumentIndex = 0;
			if (top > 0 && !skipFirstArgument)
				args[argumentIndex++] = firstArgument;

			for (int i = 2; i <= top; i++)
			{
				args[argumentIndex++] = ReadArgument(state, i, targetObject, methodInfos);
			}

			return ProcessMethod(state, caller, member.Overloads, targetObject, key, args);
		}

		int safeMethodFunc(IntPtr L)
		{
			Exception? caughtException;

			try
			{
				return methodFunc(L);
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

		return safeMethodFunc;
	}

	private bool TryPushStaticFunction(LuaState state, string key, bool compatibility)
	{
		if (!_staticFunctionRefs.TryGetValue((key, compatibility), out int funcRef))
			return false;

		state.GetRef(funcRef);
		return true;
	}

	private int PushStaticFunction(LuaState state, string key, bool compatibility, LuaFunction func)
	{
		LangProvider.GlobalLuaState.PushCFunction(func, key);
		int funcRef = LangProvider.GlobalLuaState.Ref();
		_staticFunctionRefs[(key, compatibility)] = funcRef;
		state.GetRef(funcRef);
		return 1;
	}

	private MemberEntry GetMember(string key, int atom, bool compatibility)
	{
		ref MemberEntry?[] members = ref compatibility ? ref _legacyMembers : ref _members;
		if ((uint)atom < (uint)members.Length && members[atom] is { } cached)
			return cached;

		if (atom < 0 && _namedMembers.TryGetValue((key, compatibility), out MemberEntry? named))
			return named;

		PropertyInfo? prop = ScriptService.GetScriptPropertyOfName(TargetType, key, compatibility);
		ScriptService.MethodsCacheData methods = ScriptService.ResolveMethods(TargetType, key, compatibility);
		MemberEntry member = prop == null && methods.Methods.Length == 0 ? _missingMember : new()
		{
			Property = prop,
			Access = prop != null ? GetPropertyAccessData(prop) : default,
			CanWrite = prop != null && prop.CanWrite,
			HasSetter = prop?.GetSetMethod() != null,
			Methods = methods,
			HandlesLuaState = methods.Methods.Length > 0 && methods.Methods[0].IsDefined(typeof(HandlesLuaStateAttribute)),
			Overloads = new(methods.Methods),
		};

		if (atom >= 0)
		{
			if (atom >= members.Length)
				Array.Resize(ref members, Math.Max(atom + 1, members.Length * 2));
			members[atom] = member;
		}
		else if (member != _missingMember)
		{
			_namedMembers[(key, compatibility)] = member;
		}

		return member;
	}

	private sealed class MemberEntry
	{
		public PropertyInfo? Property;
		public PropertyAccessData Access;
		public bool CanWrite;
		public bool HasSetter;
		public ScriptService.MethodsCacheData Methods;
		public bool HandlesLuaState;
		public required OverloadSet Overloads;
	}

	/// <summary>
	/// Picks the first method that accepts a list of arguments
	/// </summary>
	internal sealed class OverloadSet(MethodInfo[] methods)
	{
		private readonly List<OverloadEntry> _entries = [];

		public MethodInvocationData? Resolve(object?[] args)
		{
			foreach (OverloadEntry entry in _entries)
			{
				if (entry.Matches(args))
					return entry.Invocation;
			}

			bool dependsOnValues = false;
			MethodInvocationData? result = null;
			foreach (MethodInfo method in methods)
			{
				MethodInvocationData candidate = GetMethodInvocationData(method);
				if (candidate.Accepts(args, ref dependsOnValues))
				{
					result = candidate;
					break;
				}
			}

			// Other values of the same types may still be accepted, so a failure is only kept if it doesn't depend on them
			if ((result != null || !dependsOnValues) && _entries.Count < 16)
				_entries.Add(new(Array.ConvertAll(args, static a => a?.GetType()), result, dependsOnValues));
			return result;
		}
	}

	private readonly record struct OverloadEntry(Type?[] ArgTypes, MethodInvocationData? Invocation, bool DependsOnValues)
	{
		public bool Matches(object?[] args)
		{
			if (ArgTypes.Length != args.Length) return false;

			for (int i = 0; i < args.Length; i++)
				if (ArgTypes[i] != args[i]?.GetType()) return false;

			// Keep the method for as long as it accepts the arguments, even if an earlier one would do so too.
			// Otherwise a stat that has been set to a text would turn into a number as soon as the text is numeric.
			bool dependsOnValues = false;
			return !DependsOnValues || Invocation!.Accepts(args, ref dependsOnValues);
		}
	}

	private readonly record struct PropertyAccessData(
		ScriptPermissionFlags Permissions,
		string? ObsoleteMessage,
		ScriptPropertyAccessor? Accessor);

	internal sealed class MethodInvocationData
	{
		public required MethodInfo Method { get; init; }
		public required Type[] ParameterTypes { get; init; }
		public required object?[] DefaultValues { get; init; }
		public required int CallerParamIndex { get; init; }
		/// <summary>
		/// Types of the parameters that are filled from the script, which is all but the caller
		/// </summary>
		public required Type[] ScriptParameterTypes { get; init; }
		public required bool HasParams { get; init; }
		public required int MinArguments { get; init; }
		public required ScriptPermissionFlags Permissions { get; init; }
		public required string? ObsoleteMessage { get; init; }
		public required bool IsAsync { get; init; }
		public required Func<object?, object?[], object?>? Invoker { get; init; }

		/// <param name="dependsOnValues">Set to true if other arguments of the same types may get a different result</param>
		public bool Accepts(object?[] args, ref bool dependsOnValues)
		{
			if (args.Length < MinArguments || (!HasParams && args.Length > ScriptParameterTypes.Length))
				return false;

			for (int i = 0; i < args.Length; i++)
			{
				Type paramType = HasParams && i >= ScriptParameterTypes.Length - 1
					? ScriptParameterTypes[^1].GetElementType()!
					: ScriptParameterTypes[i];

				if (args[i] is not { } arg)
				{
					if (!paramType.IsClass && Nullable.GetUnderlyingType(paramType) == null)
						return false;
				}
				else if (!paramType.IsAssignableFrom(arg.GetType()) &&
					!ScriptService.IsObjectConvertible(arg, paramType, ref dependsOnValues))
				{
					return false;
				}
			}

			return true;
		}
	}
}
