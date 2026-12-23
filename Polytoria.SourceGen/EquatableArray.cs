// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace Polytoria.SourceGen;

/// <summary>
/// An immutable array that compares by its elements. <see cref="ImmutableArray{T}"/> compares by reference,
/// so a generator model that holds one never equals the model of the previous run and its output is generated again.
/// </summary>
internal readonly struct EquatableArray<T>(ImmutableArray<T> items) : IEquatable<EquatableArray<T>>, IEnumerable<T>
{
	private readonly ImmutableArray<T> _items = items;

	public int Length => _items.Length;

	public T this[int index] => _items[index];

	public bool Equals(EquatableArray<T> other) => _items.SequenceEqual(other._items);

	public override bool Equals(object? obj) => obj is EquatableArray<T> other && Equals(other);

	public override int GetHashCode()
	{
		int hash = 17;
		foreach (T item in _items)
		{
			hash = hash * 31 + EqualityComparer<T>.Default.GetHashCode(item);
		}

		return hash;
	}

	public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)_items).GetEnumerator();

	IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

	public static implicit operator EquatableArray<T>(ImmutableArray<T> items) => new(items);
}
