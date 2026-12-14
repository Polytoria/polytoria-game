// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Reflection;

namespace Polytoria.Scripting.Luau;

internal static partial class ScriptInterfaceInvokers
{
	internal delegate void PropertyAccessor(LuauProvider provider, LuaState state, object target);
	internal delegate object? MethodInvoker(object? target, ReadOnlySpan<object?> args);

	// Comparisons and predicate calls return through the general object invoker.
	private static readonly object BoxedTrue = true, BoxedFalse = false;
	internal static object BoxBoolean(bool value) => value ? BoxedTrue : BoxedFalse;

	internal const BindingFlags MemberFlags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

	private readonly record struct PropertyKey(Type DeclaringType, string Name);
	private readonly record struct MethodKey(Type DeclaringType, string Name, string ParameterSignature);

	private static PropertyKey KeyOf(PropertyInfo property) => new(property.DeclaringType!, property.Name);
	private static MethodKey KeyOf(MethodInfo method) => new(method.DeclaringType!, method.Name, ParameterSignature(method));

	private static string ParameterSignature(MethodInfo method)
	{
		ParameterInfo[] parameters = method.GetParameters();
		if (parameters.Length == 0) return string.Empty;
		return string.Join('|', Array.ConvertAll(parameters, static p => p.ParameterType.AssemblyQualifiedName));
	}

	private static readonly Dictionary<PropertyKey, PropertyAccessor> _getters = [];
	private static readonly Dictionary<PropertyKey, PropertyAccessor> _setters = [];
	private static readonly Dictionary<MethodKey, MethodInvoker> _invokers = [];

	private static void RegisterProperty(PropertyInfo property, PropertyAccessor getter, PropertyAccessor? setter)
	{
		_getters.Add(KeyOf(property), getter);

		if (setter != null)
			_setters.Add(KeyOf(property), setter);
	}

	private static void RegisterMethod(MethodInfo method, MethodInvoker invoker)
	{
		_invokers.Add(KeyOf(method), invoker);
	}

	public static IEnumerable<string> MemberNames()
	{
		foreach (PropertyKey key in _getters.Keys)
			yield return key.Name;

		foreach (MethodKey key in _invokers.Keys)
			yield return key.Name;
	}

	public static PropertyAccessor? TryGetGetter(PropertyInfo property)
	{
		if (_getters.TryGetValue(KeyOf(property), out var getter))
			return getter;

		for (Type? baseType = property.DeclaringType!.BaseType; baseType != null; baseType = baseType.BaseType)
		{
			if (_getters.TryGetValue(new PropertyKey(baseType, property.Name), out getter))
				return getter;
		}

		return null;
	}

	public static PropertyAccessor? TryGetSetter(PropertyInfo property)
	{
		if (_setters.TryGetValue(KeyOf(property), out var setter))
			return setter;

		for (Type? baseType = property.DeclaringType!.BaseType; baseType != null; baseType = baseType.BaseType)
		{
			if (_setters.TryGetValue(new PropertyKey(baseType, property.Name), out setter))
				return setter;
		}

		return null;
	}

	public static MethodInvoker? TryGetInvoker(MethodInfo method)
	{
		MethodKey key = KeyOf(method);
		if (_invokers.TryGetValue(key, out var invoker))
			return invoker;

		for (Type? baseType = method.DeclaringType!.BaseType; baseType != null; baseType = baseType.BaseType)
		{
			if (_invokers.TryGetValue(new MethodKey(baseType, key.Name, key.ParameterSignature), out invoker))
				return invoker;
		}

		return null;
	}
}
