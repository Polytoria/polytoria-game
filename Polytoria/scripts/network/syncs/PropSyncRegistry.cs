// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Datamodel;
using Polytoria.Shared;
using Polytoria.Utils;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace Polytoria.Networking.Synchronizers;

public sealed class PropSyncProp
{
	public required string Name { get; init; }
	public required bool HasSyncVar { get; init; }
	public required bool AllowAuthorWrite { get; init; }
	public required bool ServerOnly { get; init; }
	public required bool Unreliable { get; init; }
	public required bool IsObjectRef { get; init; }
	public required Func<NetworkedObject, object?> GetValue { get; init; }
	public required Action<NetworkedObject, object?> SetValue { get; init; }
	public required Func<object?, byte[]> Serialize { get; init; }
	internal Func<NetworkedObject, byte[]>? SerializeCurrent { get; init; }
	public required Func<byte[], object?> Deserialize { get; init; }
	public int Index { get; internal set; }
}

internal static partial class PropSyncRegistry
{
	private static readonly Dictionary<Type, PropSyncProp[]> _declaredProps = [];
	private static readonly ConcurrentDictionary<Type, Dictionary<string, PropSyncProp>> _resolvedProps = [];
	private static readonly ConcurrentDictionary<Type, PropSyncProp[]> _indexedProps = [];

	static PropSyncRegistry()
	{
		RegisterGenerated();
	}

	static partial void RegisterGenerated();

	private static void Register(Type type, PropSyncProp[] props)
	{
		_declaredProps[type] = props;
	}

	private static Dictionary<string, PropSyncProp> Resolve(Type type)
	{
		Dictionary<string, PropSyncProp> baseMap = type.BaseType != null && type.BaseType != typeof(object) ? GetProps(type.BaseType) : [];

		if (_declaredProps.TryGetValue(type, out PropSyncProp[]? declared))
		{
			int next = baseMap.Count;
			foreach (PropSyncProp prop in declared)
			{
				prop.Index = baseMap.TryGetValue(prop.Name, out PropSyncProp? baseProp) ? baseProp.Index : next++;
			}
		}

		Dictionary<string, PropSyncProp> map = [];

		for (Type? t = type; t != null && t != typeof(object); t = t.BaseType)
		{
			if (_declaredProps.TryGetValue(t, out PropSyncProp[]? props))
			{
				foreach (PropSyncProp prop in props)
				{
					map.TryAdd(prop.Name, prop);
				}
			}
		}

		return map;
	}

	internal static PropSyncProp? GetProp(Type type, string name)
	{
		return _resolvedProps.GetOrAdd(type, Resolve).GetValueOrDefault(name);
	}

	internal static PropSyncProp? GetProp(Type type, int index)
	{
		PropSyncProp[] props = GetIndexedProps(type);
		return index >= 0 && index < props.Length ? props[index] : null;
	}

	internal static Dictionary<string, PropSyncProp> GetProps(Type type)
	{
		return _resolvedProps.GetOrAdd(type, Resolve);
	}

	internal static PropSyncProp[] GetIndexedProps(Type type) => _indexedProps.GetOrAdd(type, IndexProps);

	private static PropSyncProp[] IndexProps(Type type)
	{
		Dictionary<string, PropSyncProp> map = GetProps(type);
		PropSyncProp[] props = new PropSyncProp[map.Count];
		foreach (PropSyncProp prop in map.Values)
		{
			props[prop.Index] = prop;
		}
		return props;
	}

	private static readonly object BoxedTrue = true, BoxedFalse = false;

	private static object? DeserializeBoolean(byte[] raw) =>
		raw.Length == 0 ? null : SerializeUtils.Deserialize<bool>(raw) ? BoxedTrue : BoxedFalse;

	// Property setters take objects. Reuse the boxed enum constants and validate the
	// received integer in one lookup. Only declared values enter this per-type map.
	private static class EnumValues<T> where T : struct, Enum
	{
		internal static readonly Dictionary<int, object> Defined = new();

		static EnumValues()
		{
			if (Enum.GetUnderlyingType(typeof(T)) != typeof(int)) return;
			foreach (T value in Enum.GetValues<T>()) Defined[Convert.ToInt32(value)] = value;
		}
	}

	internal static object? DeserializeEnum<T>(byte[] raw) where T : struct, Enum
	{
		try
		{
			int enumValue = SerializeUtils.Deserialize<int>(raw);

			if (!EnumValues<T>.Defined.TryGetValue(enumValue, out var value))
			{
				PT.PrintErr("Enum not defined: ", typeof(T).Name, ": ", enumValue);
				return null;
			}

			return value;
		}
		catch (Exception ex)
		{
			PT.PrintErr(ex);
			return null;
		}
	}
}
