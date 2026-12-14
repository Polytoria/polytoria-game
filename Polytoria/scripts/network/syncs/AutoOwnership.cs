// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Datamodel;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Polytoria.Client.Networking;

internal sealed class AutoOwnership
{
	private const float OwnershipRadius = 100;
	private const float OwnershipKeepRadius = OwnershipRadius * 1.2f;
	private const float OwnershipSwitchRatio = 0.75f;
	private const double OwnershipMinHold = 1;
	private const double ServerPushHold = 5;
	private const float OwnershipRestRadius = 20;
	private static readonly int MaxAutoOwned = (NetworkTransformSync.UploadBudgetBytes - TransformPacket.SnapshotHeaderSize) /
		TransformPacket.SnapshotEntrySize * 3 / 4;

	private readonly HashSet<Physical> _ownables = [];
	private readonly HashSet<RigidBody> _autoOwnables = [];
	private readonly List<(Physical Physical, int Owner)> _ownerChanges = [];
	private readonly List<(int PeerID, Vector3 Position)> _owners = [];
	private readonly Dictionary<int, int> _autoOwned = [];

	public void Add(Physical physical)
	{
		_ownables.Add(physical);
		Update(physical);
	}

	public void Update(Physical physical)
	{
		if (physical is not RigidBody body) return;
		if (!physical.Anchored && _ownables.Contains(physical))
		{
			_autoOwnables.Add(body);
		}
		else
		{
			_autoOwnables.Remove(body);
		}
	}

	public void Remove(Physical physical)
	{
		_ownables.Remove(physical);
		if (physical is RigidBody body) _autoOwnables.Remove(body);
	}

	public void ForgetPeer(int peerID)
	{
		foreach (Physical physical in _ownables.ToArray())
		{
			if (physical.NetTransformAuthority == peerID && physical is not Player)
			{
				physical.NetworkOwnershipAuto = true;
				physical.AssignNetworkOwner(1);
			}
		}
	}

	public void UpdateOwners(World root)
	{
		if (_autoOwnables.Count == 0 || root.SessionType == World.SessionTypeEnum.Creator) return;
		Players players = root.Players;
		bool auto = players.AutoNetworkOwnership;
		double now = World.LocalClock;
		_owners.Clear();
		if (auto)
		{
			foreach (Instance child in players.Children)
			{
				if (child is Player { IsReady: true } player)
					_owners.Add((player.PeerID, player.GetGlobalPosition()));
			}
		}

		_autoOwned.Clear();
		foreach (RigidBody body in _autoOwnables)
		{
			if (body.NetworkOwnershipAuto && body.NetTransformAuthority != 1)
			{
				_autoOwned[body.NetTransformAuthority] = _autoOwned.GetValueOrDefault(body.NetTransformAuthority) + 1;
			}
		}

		foreach (RigidBody body in _autoOwnables)
		{
			if (!body.NetworkOwnershipAuto || body.Anchored || body.PhysicalRoot != null || body.IsHidden || !body.ExistInNetwork) continue;
			if (_owners.Count == 0 && body.NetTransformAuthority == 1) continue;
			if (now - body.NetTransformAuthorityChangedAt < OwnershipMinHold || now - body.LastServerPush < ServerPushHold) continue;
			if (body.HasConstantForce) continue;

			Vector3 position = body.GetGlobalPosition();
			int owner = 1;
			float ownerDistance = OwnershipRadius;
			float currentDistance = float.MaxValue;
			foreach (var p in _owners)
			{
				// The current owner has a wider retention radius. Other players can
				// only win inside the distance to the best candidate seen so far.
				bool current = p.PeerID == body.NetTransformAuthority;
				float limit = current ? OwnershipKeepRadius : ownerDistance;
				float dx = p.Position.X - position.X;
				float dz = p.Position.Z - position.Z;
				if (MathF.Abs(dx) > limit || MathF.Abs(dz) > limit) continue;

				float dy = p.Position.Y - position.Y;
				float distance = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
				if (current)
				{
					currentDistance = distance;
				}
				if (distance < ownerDistance && (current || _autoOwned.GetValueOrDefault(p.PeerID) < MaxAutoOwned))
				{
					owner = p.PeerID;
					ownerDistance = distance;
				}
			}

			if (currentDistance < OwnershipKeepRadius && ownerDistance > currentDistance * OwnershipSwitchRatio)
			{
				owner = body.NetTransformAuthority;
			}
			if (owner != body.NetTransformAuthority &&
				(!auto || ownerDistance < OwnershipRestRadius || !(body.NetTransformAuthority == 1 ? body.IsAsleep : body.IsNetResting)))
			{
				_ownerChanges.Add((body, owner));
				if (body.NetTransformAuthority != 1) _autoOwned[body.NetTransformAuthority]--;
				if (owner != 1) _autoOwned[owner] = _autoOwned.GetValueOrDefault(owner) + 1;
			}
		}

		foreach (var change in _ownerChanges)
		{
			change.Physical.AssignNetworkOwner(change.Owner);
		}
		_ownerChanges.Clear();
	}
}
