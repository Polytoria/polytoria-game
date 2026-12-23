// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Polytoria.Scripting.Luau;

internal static partial class ScriptInterfaceInvokers
{
	private readonly record struct MemberKey(Type DeclaringType, string Name);

	private readonly record struct MethodKey(Type DeclaringType, string Name, Type[] ParameterTypes)
	{
		public bool Equals(MethodKey other)
		{
			return DeclaringType == other.DeclaringType && Name == other.Name && ParameterTypes.SequenceEqual(other.ParameterTypes);
		}

		public override int GetHashCode() => HashCode.Combine(DeclaringType, Name, ParameterTypes.Length);
	}

	// Members are registered per declaring type when one of them is first needed
	private static readonly Dictionary<Type, Action> _unregisteredTypes = [];
	private static readonly Dictionary<MemberKey, ScriptPropertyAccessor> _properties = [];
	private static readonly Dictionary<MethodKey, Func<object?, object?[], object?>> _invokers = [];

	private static void RegisterProperty(Type declaringType, string name, ScriptPropertyAccessor accessor)
	{
		_properties.Add(new(declaringType, name), accessor);
	}

	private static void RegisterMethod(Type declaringType, string name, Type[] parameterTypes, Func<object?, object?[], object?> invoker)
	{
		_invokers.Add(new(declaringType, name, parameterTypes), invoker);
	}

	private static void EnsureRegistered(Type declaringType)
	{
		if (_unregisteredTypes.Remove(declaringType, out Action? registerMembers))
			registerMembers();
	}

	public static IEnumerable<string> MemberNames() => _memberNames;

	public static bool DeclaresMetamethods(Type type) => _metamethodTypes.Contains(type);

	public static ScriptPropertyAccessor? TryGetAccessor(PropertyInfo property)
	{
		for (Type? type = property.DeclaringType; type != null; type = type.BaseType)
		{
			EnsureRegistered(type);
			if (_properties.TryGetValue(new(type, property.Name), out ScriptPropertyAccessor? accessor))
				return accessor;
		}

		return null;
	}

	public static Func<object?, object?[], object?>? TryGetInvoker(MethodInfo method)
	{
		Type[] parameterTypes = Array.ConvertAll(method.GetParameters(), static p => p.ParameterType);

		for (Type? type = method.DeclaringType; type != null; type = type.BaseType)
		{
			EnsureRegistered(type);
			if (_invokers.TryGetValue(new(type, method.Name, parameterTypes), out var invoker))
				return invoker;
		}

		return null;
	}
}
