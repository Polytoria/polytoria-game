// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Polytoria.Datamodel.Resources;

[Abstract]
public partial class BaseAsset : NetworkedObject
{
	private const int DeleteTimeoutSec = 60;
	public List<NetworkedObject> LinkedTo = [];

	private static readonly List<Type> _allDerivedTypes = [];
	internal bool PendingDeletion = false;

	[Export]
	public int LinkCount = 0;

	private Timer? _timer;
	private readonly Dictionary<NetworkedObject, Link> _links = new(ReferenceEqualityComparer.Instance);

	protected static void RegisterType<T>() where T : BaseAsset
	{
		_allDerivedTypes.Add(typeof(T));
	}

	/// <summary>
	/// Assign an asset to the backing field of a property and move the link of its owner along
	/// </summary>
	internal static void Assign<T>(ref T? field, T? value, NetworkedObject owner) where T : BaseAsset
	{
		if (field == value) return;
		field?.UnlinkFrom(owner);
		field = value;
		value?.LinkTo(owner);
	}

	/// <summary>
	/// Register a use of this asset. An object that uses it for several properties has to link once for each of them
	/// </summary>
	public void LinkTo(NetworkedObject obj)
	{
		if (_links.TryGetValue(obj, out Link? link))
		{
			link.Uses++;
			return;
		}

		void onDeleted() => RemoveLink(obj);
		_links.Add(obj, new(onDeleted));
		obj.Deleted += onDeleted;

		if (Node.IsInstanceValid(_timer))
		{
			_timer.Stop();
		}
		PendingDeletion = false;

		Root = obj.Root;
		LinkedTo.Add(obj);
		LinkCount++;

		if (Root != null && Root.Network != null)
		{
			if (Root.Network.IsServer || !ExistInNetwork)
			{
				Name = ClassName;
				NetworkParent = Root.Assets;
			}
		}

	}

	/// <summary>
	/// Release a single use registered with <see cref="LinkTo"/>
	/// </summary>
	public void UnlinkFrom(NetworkedObject obj)
	{
		if (_links.TryGetValue(obj, out Link? link) && --link.Uses == 0)
		{
			RemoveLink(obj);
		}
	}

	private void RemoveLink(NetworkedObject obj)
	{
		if (!_links.Remove(obj, out Link? link)) return;
		obj.Deleted -= link.OnDeleted;
		LinkedTo.RemoveAt(LinkedTo.FindIndex(linked => ReferenceEquals(linked, obj)));

		Root = obj.Root;
		LinkCount--;
		if (LinkedTo.Count == 0)
		{
			PendingDeletion = true;
			StartDeleteTimer();
		}
	}

	private void StartDeleteTimer()
	{
		if (!Node.IsInstanceValid(GDNode)) return;

		if (!Node.IsInstanceValid(_timer))
		{
			_timer = new() { OneShot = true };
			_timer.Timeout += DeleteTimerTimeout;
			GDNode.AddChild(_timer, @internal: Node.InternalMode.Back);
		}
		_timer.Start(DeleteTimeoutSec);
	}

	private void DeleteTimerTimeout()
	{
		// The server deletes the assets it created, objects that are hidden from the clients can still use them
		if (ExistInNetwork && Root?.Network is { IsServer: false }) return;

		if (PendingDeletion)
		{
			if (IsHeldByScript())
				StartDeleteTimer();
			else
				Delete();
		}
	}

	/// <summary>
	/// Check if a script can still assign this asset again. Handlers connected to the asset usually refer to it themselves,
	/// so it doesn't count as held if it has any, otherwise they would keep it forever
	/// </summary>
	private bool IsHeldByScript()
	{
		return !HasConnectedHandlers && Root?.ScriptService?.IsReferenced(this) == true;
	}

	private protected virtual bool HasConnectedHandlers => HasBaseSignalConnections;

	public static IReadOnlyList<Type> GetAllDerivedTypesOf(Type baseType)
	{
		if (!typeof(BaseAsset).IsAssignableFrom(baseType))
			throw new ArgumentException("Type must inherit from BaseAsset", nameof(baseType));

		return [.. _allDerivedTypes.Where(t => baseType.IsAssignableFrom(t))];
	}

	private sealed class Link(Action onDeleted)
	{
		public readonly Action OnDeleted = onDeleted;
		public int Uses = 1;
	}
}
