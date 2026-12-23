// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Generic;
using Godot;
using Polytoria.Attributes;
using Polytoria.Shared;
using Polytoria.Utils;

namespace Polytoria.Datamodel;

[Instantiable]
public partial class Weld : Instance
{
	static readonly Dictionary<Instance, List<Weld>> _connections = new();
	static readonly Dictionary<Instance, System.Action> _handlers = new();

	Instance? _part0;
	Instance? _part1;
	Transform3D _c0 = Transform3D.Identity;
	Transform3D _c1 = Transform3D.Identity;
	bool _enabled = true;
	bool _needsRebuild;
	bool _repairQueued;
	bool _part0IsParentDefault;
	Generic6DofJoint3D? _joint;

	bool IsInTree => Node.IsInstanceValid(GDNode) && GDNode.IsInsideTree();

	public static IEnumerable<Weld> GetWeldsFor(Instance part)
	{
		if (part == null || part.IsDeleted)
			return System.Array.Empty<Weld>();
		if (_connections.TryGetValue(part, out List<Weld>? list))
			return list.ToArray();
		return System.Array.Empty<Weld>();
	}

	/// <summary>
	/// Must be called when a part enters the tree or is moved within it, its body loses all joints on the way
	/// </summary>
	internal static void OnPartMoved(Instance part)
	{
		if (!_connections.TryGetValue(part, out List<Weld>? welds)) return;
		foreach (Weld weld in welds)
		{
			weld.DestroyJoint();
			weld.QueueRepair();
		}
	}

	[Editable, ScriptProperty]
	public Instance? Part0
	{
		get => _part0;
		set
		{
			if (_part0 == value) return;
			if (value != null && value == _part1) return;
			_part0IsParentDefault = false;
			Unregister(_part0);
			_part0 = value;
			Register(_part0);
			OnPropertyChanged();
			RequestRebuild();
		}
	}

	[Editable, ScriptProperty]
	public Instance? Part1
	{
		get => _part1;
		set
		{
			if (_part1 == value) return;
			if (value != null && value == _part0)
			{
				// The parent only stands in for a Part0 that is not known yet
				if (!_part0IsParentDefault) return;
				Part0 = null;
			}
			Unregister(_part1);
			_part1 = value;
			Register(_part1);
			OnPropertyChanged();
			RequestRebuild();
		}
	}

	[SyncVar]
	public Transform3D C0
	{
		get => _c0;
		set
		{
			if (_c0 == value) return;
			_c0 = value;
			OnPropertyChanged();
			RequestRebuild();
		}
	}

	[SyncVar]
	public Transform3D C1
	{
		get => _c1;
		set
		{
			if (_c1 == value) return;
			_c1 = value;
			OnPropertyChanged();
			RequestRebuild();
		}
	}

	[Editable, ScriptProperty, DefaultValue(true)]
	public bool Enabled
	{
		get => _enabled;
		set
		{
			if (_enabled == value) return;
			_enabled = value;
			OnPropertyChanged();
			RequestRebuild();
		}
	}

	[ScriptMethod]
	public void Break()
	{
		Enabled = false;
		Part0 = null;
		Part1 = null;
	}

	public override void EnterTree()
	{
		base.EnterTree();

		if (_part0 == null && Parent is Physical)
		{
			Part0 = Parent;
			_part0IsParentDefault = true;
		}

		if (_needsRebuild)
		{
			// Creators move welded parts freely, only running worlds restore the offset
			RebuildJoint(Root?.SessionType == World.SessionTypeEnum.Creator);
			QueueRepair();
		}
	}

	public override void ExitTree()
	{
		DestroyJoint();
		_needsRebuild = true;
		base.ExitTree();
	}

	public override void PreDelete()
	{
		DestroyJoint();
		Unregister(_part0);
		Unregister(_part1);
		base.PreDelete();
	}


	void Register(Instance? part)
	{
		if (part == null || part.IsDeleted) return;
		if (!_connections.TryGetValue(part, out List<Weld>? list))
		{
			list = new List<Weld>();
			_connections[part] = list;
			System.Action handler = () => OnPartDeleted(part);
			part.Deleted += handler;
			_handlers[part] = handler;
		}
		if (!list.Contains(this))
			list.Add(this);
	}

	void Unregister(Instance? part)
	{
		if (part == null) return;
		if (_connections.TryGetValue(part, out List<Weld>? list))
		{
			list.Remove(this);
			if (list.Count == 0)
			{
				_connections.Remove(part);
				if (_handlers.TryGetValue(part, out var handler))
				{
					part.Deleted -= handler;
					_handlers.Remove(part);
				}
			}
		}
	}

	static void OnPartDeleted(Instance part)
	{
		if (_handlers.TryGetValue(part, out var handler))
		{
			part.Deleted -= handler;
			_handlers.Remove(part);
		}

		if (_connections.TryGetValue(part, out var list))
		{
			foreach (var weld in list.ToArray())
			{
				var other = weld._part0 == part ? weld._part1 : weld._part0;
				if (other != null && _connections.TryGetValue(other, out var otherList))
				{
					otherList.Remove(weld);
					if (otherList.Count == 0)
					{
						_connections.Remove(other);
						if (_handlers.TryGetValue(other, out var otherHandler))
						{
							other.Deleted -= otherHandler;
							_handlers.Remove(other);
						}
					}
				}

				weld._enabled = false;
				weld._part0 = null;
				weld._part1 = null;
				weld.DestroyJoint();
			}
			_connections.Remove(part);
		}
	}

	void RequestRebuild()
	{
		if (IsInTree)
		{
			RebuildJoint();
		}
		else
		{
			_needsRebuild = true;
		}
	}

	// Children enter the tree before their ancestors are moved, so node paths are only final once the whole move is done
	void QueueRepair()
	{
		if (_repairQueued || !_enabled) return;
		_repairQueued = true;
		PT.CallDeferred(RepairJoint);
	}

	void RepairJoint()
	{
		_repairQueued = false;
		// The node stays in the tree when the parent is set to null, but the weld is off then
		if (Parent == null || !IsInTree || IsJointLinked()) return;

		if (_needsRebuild || IsAssembly())
			RebuildJoint(true);
		else
			DestroyJoint();
	}

	// Scripts take a part off by moving it out of the model or tool that holds both parts
	bool IsAssembly()
	{
		for (Instance? group = _part0; group != null && !group.GetType().IsDefinedCached(typeof(StaticAttribute), false); group = group.Parent)
		{
			if (group == _part1 || (_part1 != null && group.IsAncestorOf(_part1))) return true;
		}
		return false;
	}

	bool IsJointLinked()
	{
		return _joint != null && _part0 is Dynamic dyn0 && _part1 is Dynamic dyn1 &&
			_joint.GetNodeOrNull(_joint.NodeA) == dyn0.GDNode3D && _joint.GetNodeOrNull(_joint.NodeB) == dyn1.GDNode3D;
	}

	/// <param name="keepPlace">Weld the parts where they are now instead of moving Part1 back to its offset</param>
	void RebuildJoint(bool keepPlace = false)
	{
		_needsRebuild = false;
		DestroyJoint();

		if (!_enabled) return;
		if (_part0 == null || _part1 == null) return;
		if (_part0 == _part1) return;
		if (_part0.IsDeleted || _part1.IsDeleted) return;
		if (_part0 is not Dynamic dyn0 || _part1 is not Dynamic dyn1) return;

		Node3D node0 = dyn0.GDNode3D;
		Node3D node1 = dyn1.GDNode3D;

		if (node0 == null || node1 == null) return;
		if (!node0.IsInsideTree() || !node1.IsInsideTree())
		{
			_needsRebuild = true;
			return;
		}

		if (node0 is not PhysicsBody3D body0 || node1 is not PhysicsBody3D body1) return;

		Transform3D part0Transform = node0.GlobalTransform;
		Transform3D part1Transform = node1.GlobalTransform;

		if (keepPlace ? HasAuthority : _c0 == Transform3D.Identity && _c1 == Transform3D.Identity)
		{
			CaptureC0(part0Transform, part1Transform);
		}

		Transform3D targetPart1 = part0Transform * _c0 * _c1.AffineInverse();

		if (!keepPlace && !part1Transform.IsEqualApprox(targetPart1))
		{
			dyn1.SetGlobalTransform(new Transform3D(
				targetPart1.Basis.Orthonormalized().ScaledLocal(dyn1.NodeSize),
				targetPart1.Origin));
		}

		// A new joint has all axes locked. It is configured before it enters the tree, so the physics server builds it once
		_joint = new Generic6DofJoint3D
		{
			Transform = part0Transform * _c0,
			NodeA = GetPathFromJoint(body0),
			NodeB = GetPathFromJoint(body1)
		};
		GDNode.AddChild(_joint);
	}

	NodePath GetPathFromJoint(PhysicsBody3D body)
	{
		return $"../{GDNode.GetPathTo(body)}";
	}

	void CaptureC0(Transform3D part0Transform, Transform3D part1Transform)
	{
		Transform3D c0 = part0Transform.AffineInverse() * part1Transform * _c1;
		if (_c0.IsEqualApprox(c0)) return;
		_c0 = c0;
		OnPropertyChanged(nameof(C0));
	}

	void DestroyJoint()
	{
		if (_joint != null)
		{
			if (Node.IsInstanceValid(_joint))
			{
				_joint.QueueFree();
			}

			_joint = null;
		}
	}
}
