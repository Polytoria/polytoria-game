// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Generic;
using Godot;
using Polytoria.Attributes;

namespace Polytoria.Datamodel;

[Instantiable]
public partial class Weld : Instance
{
	static readonly Dictionary<Instance, List<Weld>> _connections = new();
	static readonly Dictionary<Instance, System.Action> _handlers = new();

	Transform3D _c0 = Transform3D.Identity;
	Transform3D _c1 = Transform3D.Identity;
	bool _needsRebuild;
	Generic6DofJoint3D? _joint;

	public static IEnumerable<Weld> GetWeldsFor(Instance part)
	{
		if (part == null || part.IsDeleted)
			return System.Array.Empty<Weld>();
		if (_connections.TryGetValue(part, out List<Weld>? list))
			return list.ToArray();
		return System.Array.Empty<Weld>();
	}

	[Editable, ScriptProperty]
	public Instance? Part0
	{
		get;
		set
		{
			if (field == value) return;
			if (value != null && value == Part1) return;
			Unregister(field);
			field = value;
			Register(field);
			OnPropertyChanged();
			RequestRebuild();
		}
	}

	[Editable, ScriptProperty]
	public Instance? Part1
	{
		get;
		set
		{
			if (field == value) return;
			if (value != null && value == Part0) return;
			Unregister(field);
			field = value;
			Register(field);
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
			RequestRebuild();
		}
	}

	[Editable, ScriptProperty, DefaultValue(true)]
	public bool Enabled
	{
		get;
		set
		{
			if (field == value) return;
			field = value;
			OnPropertyChanged();
			RequestRebuild();
		}
	} = true;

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

		if (Part0 == null && Parent is Physical)
		{
			Part0 = Parent;
		}

		if (_needsRebuild)
		{
			RebuildJoint();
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
		Unregister(Part0);
		Unregister(Part1);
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
				var other = weld.Part0 == part ? weld.Part1 : weld.Part0;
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

				weld.Enabled = false;
				weld.Part0 = null;
				weld.Part1 = null;
				weld.DestroyJoint();
			}
			_connections.Remove(part);
		}
	}

	void RequestRebuild()
	{
		if (GDNode.IsInsideTree())
		{
			RebuildJoint();
		}
		else
		{
			_needsRebuild = true;
		}
	}

	void RebuildJoint()
	{
		_needsRebuild = false;
		DestroyJoint();

		if (!Enabled) return;
		if (Part0 == null || Part1 == null) return;
		if (Part0 == Part1) return;
		if (Part0.IsDeleted || Part1.IsDeleted) return;
		if (Part0 is not Dynamic dyn0 || Part1 is not Dynamic dyn1) return;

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
		TryAutoComputeC0(part0Transform, node1.GlobalTransform);

		Transform3D targetPart1 = part0Transform * _c0 * _c1.AffineInverse();

		Vector3 part1Size = dyn1.Size;
		dyn1.SetGlobalTransform(new Transform3D(
			targetPart1.Basis.Orthonormalized().Scaled(part1Size),
			targetPart1.Origin));

		_joint = new Generic6DofJoint3D();
		GDNode.AddChild(_joint);
		_joint.GlobalTransform = part0Transform * _c0;
		_joint.NodeA = body0.GetPath();
		_joint.NodeB = body1.GetPath();

		LockLinearAxis("linear_limit_x");
		LockLinearAxis("linear_limit_y");
		LockLinearAxis("linear_limit_z");
		LockAngularAxis("angular_limit_x");
		LockAngularAxis("angular_limit_y");
		LockAngularAxis("angular_limit_z");
	}

	void TryAutoComputeC0(Transform3D part0Transform, Transform3D part1Transform)
	{
		if (_c0 == Transform3D.Identity && _c1 == Transform3D.Identity)
		{
			_c0 = part0Transform.AffineInverse() * part1Transform;
		}
	}

	void LockLinearAxis(string axis)
	{
		if (_joint == null) return;
		_joint.Set($"{axis}/enabled", true);
		_joint.Set($"{axis}/lower_distance", 0f);
		_joint.Set($"{axis}/upper_distance", 0f);
	}

	void LockAngularAxis(string axis)
	{
		if (_joint == null) return;
		_joint.Set($"{axis}/enabled", true);
		_joint.Set($"{axis}/lower_angle", 0f);
		_joint.Set($"{axis}/upper_angle", 0f);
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
