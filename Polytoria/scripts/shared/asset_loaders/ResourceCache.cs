// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace Polytoria.Shared.AssetLoaders;

internal interface ICachedResource
{
	Resource Resource { get; set; }
}

/// <summary>
/// Keeps resources loaded until <see cref="Release"/>, and after that only for as long as something else uses them
/// </summary>
internal sealed class ResourceCache<TKey, TItem> where TKey : notnull where TItem : struct, ICachedResource
{
	private readonly ConcurrentDictionary<TKey, TItem> _items = [];
	private readonly ConcurrentDictionary<TKey, (TItem Item, WeakReference<Resource> Resource)> _released = [];

	public int Count => _items.Count;
	public IEnumerable<TItem> Items => _items.Values;

	public void Add(TKey key, TItem item)
	{
		_items[key] = item;
	}

	public bool TryGet(TKey key, out TItem item)
	{
		if (_items.TryGetValue(key, out item)) return true;
		if (!_released.TryRemove(key, out var released) || !released.Resource.TryGetTarget(out Resource? resource)) return false;

		item = released.Item;
		item.Resource = resource;
		_items[key] = item;
		return true;
	}

	/// <summary>
	/// Stop keeping the current resources loaded. Those requested again before they are freed are kept like before
	/// </summary>
	public void Release()
	{
		_released.Clear();
		foreach ((TKey key, TItem item) in _items)
		{
			TItem released = item;
			released.Resource = null!;
			_released[key] = (released, new(item.Resource));
		}
		_items.Clear();
	}
}
