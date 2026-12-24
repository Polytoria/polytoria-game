// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Shared;
using System;

namespace Polytoria.Datamodel;

[Instantiable]
public partial class Part : Entity
{
	private CollisionShape3D _collider = null!;
	private ShapeEnum _shape;
	private PartMaterialEnum _material;
	private Color _color = new(1, 1, 1);
	private bool _castShadows;

	internal Shape3D ColliderShape => _collider.Shape;
	public event Action? ShapeChanged;

	public int BridgeID = -1;

	private static readonly bool _debugFace = OS.HasFeature("debug-face");

	public override void EnterTree()
	{
		Root?.Bridge?.MarkDirty(this);

		base.EnterTree();
	}

	public override void Init()
	{
		base.Init();
		GDNode3D.AddChild(_collider = new(), false, Node.InternalMode.Back);
		SetRemoteLinkTarget(_collider, GDNode3D);

		if (_debugFace)
		{
			RayCast3D raycast = new()
			{
				TargetPosition = new(0, 0, 2)
			};
			GDNode3D.AddChild(raycast);
		}

		Shape = this is Truss ? ShapeEnum.Truss : ShapeEnum.Brick;
	}

	public override void PreDelete()
	{
		RemoveCollisionShape(_collider);
		base.PreDelete();
	}

	public override void Ready()
	{
		UpdateMeshSize();
		UpdateShape();
		UpdateCollision();

		base.Ready();
	}

	internal override void OnNodeSizeChanged(Vector3 newSize)
	{
		UpdateMeshSize();
		ShapeChanged?.Invoke();
		base.OnNodeSizeChanged(newSize);
	}

	private void UpdateMeshSize()
	{
		if (_collider == null) return;
		SetRemoteLinkScale(_collider, NodeSize);
		if (_collider.GetParent() == GDNode3D)
		{
			_collider.Scale = NodeSize;
		}
	}

	[Editable, ScriptProperty, DefaultValue(ShapeEnum.Brick)]
	public ShapeEnum Shape
	{
		get => _shape;
		set
		{
			if (_shape == value)
			{
				return;
			}

			_shape = value;

			ShapeChanged?.Invoke();
			if (IsPropReady)
			{
				UpdateShape();
			}
			OnPropertyChanged();

			OnPropertyChanged(nameof(Volume));
		}
	}

	[Editable, ScriptProperty, DefaultValue(PartMaterialEnum.SmoothPlastic)]
	public PartMaterialEnum Material
	{
		get => _material;
		set
		{
			if (_material == value)
			{
				return;
			}

			_material = value;

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public override Color Color
	{
		get => _color;
		set
		{
			if (_color == value)
			{
				return;
			}

			_color = value;
			//GD.PushWarning("Set color: ", _color);

			UpdateCamLayer();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue(true)]
	public override bool CastShadows
	{
		get => _castShadows;
		set
		{
			if (_castShadows == value)
			{
				return;
			}

			_castShadows = value;

			OnPropertyChanged();
		}
	}

	private static float GetVolumeFactor(ShapeEnum shape)
	{
		return shape switch
		{
			ShapeEnum.Brick => 1,
			ShapeEnum.Sphere => MathF.PI * 0.5f / 3f,
			ShapeEnum.Cylinder => MathF.PI * 0.5f * 0.5f, // extruded circle
			ShapeEnum.Cone => MathF.PI * 0.5f * 0.5f / 3f, // Corner but with circle instead of square base
			ShapeEnum.Wedge => 0.5f,
			ShapeEnum.Corner => 1f / 3f,
			ShapeEnum.Bevel => MathF.PI * 0.5f * 0.5f, // quarter of a circle, but 2² = 4 times larger
			ShapeEnum.Concave => 1 - MathF.PI * 0.5f * 0.5f, // complement of the above
			ShapeEnum.Truss =>
				12f * 0.1f * 0.1f * 0.8f + 8f * 0.1f * 0.1f * 0.1f + // frame part
				4f * (0.8f * 0.8f - 0.7f * 0.7f) * 0.1f, // crossbeams part
			ShapeEnum.Frame => 12 * 0.1f * 0.1f * 0.8f + 8 * 0.1f * 0.1f * 0.1f, // edge thickness = 0.1
			ShapeEnum.Octant => MathF.PI * 0.5f / 3f, // 8th of a sphere, but 2³ = 8 times larger
			ShapeEnum.Torus => MathF.PI * MathF.PI / 25f, // = (2 * π² * 0.5² * 2) / 25
														  // tube radius: 0.5, radius to tube center: 2
			ShapeEnum.BeveledCorner => 2f / 3f, // integral(0, 1){sqrt(1 - x²)² * dx}
			ShapeEnum.ConcaveCorner => 5f / 3f - MathF.PI * 0.5f, // integral(0, 1){(1 - sqrt(1 - x²))² * dx}
			ShapeEnum.TriangleCorner => 1f / 6f,
			ShapeEnum.TriangleConcaveCorner => 1f + MathF.PI * (2f * Mathf.Sqrt2 / 3f - 1.25f),
			//   ___-o-
			//  |c/   |
			// o/  i  |
			// ||_____|
			// slice at the middle depth

			// 3 shapes: inner, corner (target), outer
			//   outer (one of the 3 other parts of the sphere octant lying outside the cube with radius = sqrt(2))
			// corner = 1 - inner
			// inner = (inner + 2 outer) - 2 outer
			// outer = (inner + 3 outer) - (inner + 2 outer)
			// (inner + 3 outer) = (π * radius³ * 4/3)/8 // sphere/8
			// (inner + 2 outer) = integral(0, 1){π * sqrt(radius² - x²)² * dx} = π * 5/3
			_ => 1
		};
	}

	[VisibleProperty, ScriptProperty]
	public override float Volume => Size.X * Size.Y * Size.Z * GetVolumeFactor(Shape);

	internal bool IsHeld = false;

	internal void UpdateShape()
	{
		if (_collider == null) return;
		(_, Shape3D shape) = Globals.LoadShape(_shape.ToString());
		_collider.Shape = shape;
		PostCollisionShapeUpdate(_collider);
	}

	private Aabb PointsToBound(Vector3[] points, Basis transform)
	{
		Aabb bound = new(Vector3.Zero, Vector3.Zero);

		foreach (Vector3 point in points)
		{
			bound = bound.Expand(transform * point);
		}

		return bound;
	}

	public override Aabb GetSelfBound()
	{
		Transform3D t = GetGlobalTransform();

		Vector3 localSize = Size;
		Vector3 he = localSize / 2f;

		// get pure rotation matrix
		Basis rot = t.Basis.Orthonormalized();

		Vector3 center = t.Origin;

		Aabb bound;
		switch (Shape)
		{
			case ShapeEnum.Wedge:
				bound = PointsToBound([
					new( 1,-1, 1 ),
					new(-1, 1, 1 ),
					new(-1,-1, 1 ),
					new( 1,-1,-1 ),
					new(-1, 1,-1 ),
					new(-1,-1,-1 ),
				], rot.ScaledLocal(he));
				bound.Position += center;
				return bound;
			case ShapeEnum.Corner:
				bound = PointsToBound([
					new( 1,-1, 1 ),
					new(-1,-1, 1 ),
					new( 1,-1,-1 ),
					new(-1,-1,-1 ),
					new(-1, 1,-1 ),
				], rot.ScaledLocal(he));
				bound.Position += center;
				return bound;
			case ShapeEnum.Concave:
				bound = PointsToBound([
					new( 1,-1,-1 ),
					new( 1, 1, 1 ),
					new( 1,-1, 1 ),
					new(-1,-1,-1 ),
					new(-1, 1, 1 ),
					new(-1,-1, 1 ),
				], rot.ScaledLocal(he));
				bound.Position += center;
				return bound;
			case ShapeEnum.ConcaveCorner:
				bound = PointsToBound([
					new( 1,-1,-1 ),
					new( 1,-1, 1 ),
					new(-1,-1,-1 ),
					new(-1, 1, 1 ),
					new(-1,-1, 1 ),
				], rot.ScaledLocal(he));
				bound.Position += center;
				return bound;
			case ShapeEnum.TriangleCorner:
			case ShapeEnum.TriangleConcaveCorner:
				bound = PointsToBound([
					new( 1,-1, 1 ),
					new(-1,-1,-1 ),
					new(-1, 1, 1 ),
					new(-1,-1, 1 ),
				], rot.ScaledLocal(he));
				bound.Position += center;
				return bound;
			case ShapeEnum.Brick:
			case ShapeEnum.Truss:
			case ShapeEnum.Frame:
			default: // Sphere Cylinder Cone Bevel Octant Torus BeveledCorner are currently unimplemented
				Vector3 worldExtents = rot.X.Abs() * he.X + rot.Y.Abs() * he.Y + rot.Z.Abs() * he.Z;
				return new(center - worldExtents, worldExtents * 2);
		}
	}

	[ScriptEnum("PartShape")]
	public enum ShapeEnum
	{
		Brick = 0,
		Sphere = 1,
		Cylinder = 2,
		Cone = 3,
		Wedge = 4,
		Corner = 5,
		Bevel = 6,
		Concave = 7,
		Truss = 8,
		Frame = 9,
		Octant = 10,
		Torus = 11,
		BeveledCorner = 12,
		ConcaveCorner = 13,
		TriangleCorner = 14,
		TriangleConcaveCorner = 15
	}

	[Attributes.Obsolete("This should not be used, it's here only for compatibility with legacy scripts.")]
	public enum LegacyShapeEnum
	{
		Brick = 0,
		Ball = 1,
		Cylinder = 2,
		Wedge = 4,
		Truss = 8,
		TrussFrame = 9,
		Bevel = 6,
		QuarterPipe = 7,
		Cone = 3,
		CornerWedge = 5,
	}

	[ScriptEnum]
	[CreatorEnumOptions(SortOption = EnumSortOption.Alphabetical)]
	public enum PartMaterialEnum
	{
		SmoothPlastic,
		Brick,
		Concrete,
		Dirt,
		Fabric,
		Grass,
		Ice,
		Marble,
		Metal,
		MetalGrid,
		MetalPlate,
		Neon,
		Planks,
		Plastic,
		Plywood,
		RustyIron,
		Sand,
		Sandstone,
		Snow,
		Stone,
		Wood
	}
}
