// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Attributes;
using Polytoria.Datamodel;
using Polytoria.Shared;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;

namespace Polytoria.Formats;

public sealed class DatamodelMetaProp
{
	public required string Name { get; init; }
	public required PropertyInfo Property { get; init; }
	public required Type PropertyType { get; init; }
	public required bool IsEditable { get; init; }
	public required bool HasSaveInclude { get; init; }
	public required bool HasCloneInclude { get; init; }
	public required bool HasCloneIgnore { get; init; }
	public required bool HasSaveIgnore { get; init; }
	public required bool IsObsolete { get; init; }
	public required bool IsFileLink { get; init; }
	public required bool IsObjectRef { get; init; }
	public required Func<NetworkedObject, object?>? GetValue { get; init; }
	public required Action<NetworkedObject, object?>? SetValue { get; init; }

	internal Action<NetworkedObject, NetworkedObject>? CopyValue { get; init; }
	internal Func<NetworkedObject, object, object?>? GetNonDefault { get; init; }

	public object? Get(NetworkedObject obj) => GetValue!(obj);

	public void Set(NetworkedObject obj, object? value) => SetValue!(obj, value);
}

internal static partial class DatamodelMetaRegistry
{
	private static readonly Dictionary<Type, DatamodelMetaProp[]> _declaredProps = [];
	private static readonly ConcurrentDictionary<Type, Dictionary<string, DatamodelMetaProp>> _resolvedProps = [];
	private static readonly ConcurrentDictionary<Type, SaveSchema> _saveProps = [];
	private static readonly ConcurrentDictionary<Type, DatamodelMetaProp[]> _cloneProps = [];

	internal readonly record struct SaveProperty(DatamodelMetaProp Property, object? DefaultValue);
	internal readonly record struct SaveSchema(SaveProperty[] Properties, int InitialCapacity);

	static DatamodelMetaRegistry()
	{
		RegisterGenerated();
	}

	static partial void RegisterGenerated();

	private static void Register(Type type, DatamodelMetaProp[] props)
	{
		_declaredProps[type] = props;
	}

	private static Dictionary<string, DatamodelMetaProp> Resolve(Type type)
	{
		Dictionary<string, DatamodelMetaProp> map = [];

		for (Type? t = type; t != null && t != typeof(object); t = t.BaseType)
		{
			if (_declaredProps.TryGetValue(t, out DatamodelMetaProp[]? props))
			{
				foreach (DatamodelMetaProp prop in props)
				{
					map.TryAdd(prop.Name, prop);
				}
			}
		}

		return map;
	}

	// Save maps omit defaults. Box only the values that actually enter the map.
	private static object? BoxNonDefault<T>(T value, object expected) where T : struct =>
		expected is T other && EqualityComparer<T>.Default.Equals(other, value) ? null : value;

	internal static SaveSchema GetSaveSchema(Type type) => _saveProps.GetOrAdd(type, static t =>
	{
		List<SaveProperty> results = [];
		int capacity = 0;
		foreach (var prop in GetProps(t).Values)
		{
			if (!(prop.IsEditable || prop.HasSaveInclude) || prop.IsObsolete || prop.HasSaveIgnore || !prop.Property.CanRead)
				continue;

			object? defaultValue = null;
			if (prop.Property.GetCustomAttribute<DefaultValueAttribute>() is { } attribute)
			{
				try
				{
					defaultValue = Convert.ChangeType(attribute.DefaultValue, prop.PropertyType);
				}
				catch (Exception ex)
				{
					PT.PrintErr(ex);
					continue;
				}
			}
			// Estimate the common case once per type. Arrays such as Tags also occupy a
			// slot when empty, while object references and omitted defaults often do not.
			if (defaultValue == null && !prop.IsObjectRef) capacity++;
			results.Add(new(prop, defaultValue));
		}
		return new([.. results], capacity);
	});

	internal static DatamodelMetaProp[] GetCloneProperties(Type type) => _cloneProps.GetOrAdd(type, static t =>
	{
		List<DatamodelMetaProp> results = [];
		foreach (var prop in GetProps(t).Values)
		{
			if ((prop.IsEditable || prop.HasCloneInclude) && !prop.HasCloneIgnore && prop.Property.CanWrite)
				results.Add(prop);
		}
		return [.. results];
	});

	internal static Dictionary<string, DatamodelMetaProp> GetProps(Type type)
	{
		return _resolvedProps.GetOrAdd(type, Resolve);
	}
}
