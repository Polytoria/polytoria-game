// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Datamodel;
using Polytoria.Datamodel.Creator;
using Polytoria.Utils;

namespace Polytoria.Creator.Spatial;

public partial class SelectionBox : Node
{
	private static readonly Color _defaultColor = new(1f, 0.5f, 0f);
	private static readonly ArrayMesh _boxMesh = CreateBoxMesh(CreateMaterial(_defaultColor, false));
	private static readonly ArrayMesh _boxXrayMesh = CreateBoxMesh(CreateMaterial(_defaultColor, true));

	private Dynamic? _target;
	public Gizmos? RootGizmos { get; set; }
	public World Root = null!;
	public Dynamic? Target
	{
		get => _target;
		set
		{
			GenerateBoxes();
			if (_target != value)
			{
				_target?.TransformChanged -= UpdateBox;
				if (_target is Part p)
				{
					p.ShapeChanged -= UpdateBox;
				}
				_target = value;
				// When the target changes drop the cache so the new target recalculates its bounds.
				InvalidateBoundCache();
				UpdateBox();
				_target?.TransformChanged += UpdateBox;
				if (_target is Part p2)
				{
					p2.ShapeChanged += UpdateBox;
				}
			}
		}
	}
	public Color SelectionColor
	{
		get;
		set
		{
			if (field == value) return;
			field = value;
			GenerateBoxes();
			_selectionBoxMesh.MaterialOverride = CreateMaterial(value, false);
			_selectionBoxXrayMesh.MaterialOverride = CreateMaterial(value, true);
		}
	} = _defaultColor;

	private MeshInstance3D _selectionBoxMesh = null!;
	private MeshInstance3D _selectionBoxXrayMesh = null!;

	private Aabb? _cachedGlobalBounds = null;
	private Vector3 _cachedTargetPosition;

	private bool _boxGenerated = false;

	public override void _EnterTree()
	{
		GenerateBoxes();
		// Setting a target already updates the box
		if (Target == null) UpdateBox();
		base._EnterTree();
	}

	public override void _ExitTree()
	{
		_selectionBoxMesh?.QueueFree();
		_selectionBoxXrayMesh?.QueueFree();
		base._ExitTree();
	}

	private void GenerateBoxes()
	{
		if (_boxGenerated) return;
		_boxGenerated = true;

		_selectionBoxMesh = new MeshInstance3D { Mesh = _boxMesh };
		Root.GDNode.AddChild(_selectionBoxMesh, @internal: Node.InternalMode.Back);

		_selectionBoxXrayMesh = new MeshInstance3D { Mesh = _boxXrayMesh };
		Root.GDNode.AddChild(_selectionBoxXrayMesh, @internal: Node.InternalMode.Back);
	}

	private static StandardMaterial3D CreateMaterial(Color color, bool xray) => new()
	{
		ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
		NoDepthTest = xray,
		Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
		AlbedoColor = xray ? color * new Color(1f, 1f, 1f, 0.2f) : color
	};

	private static ArrayMesh CreateBoxMesh(StandardMaterial3D material)
	{
		Aabb aabb = new(new Vector3(-0.5f, -0.5f, -0.5f), new Vector3(1, 1, 1));

		using SurfaceTool st = new();
		st.Begin(Godot.Mesh.PrimitiveType.Lines);

		for (int i = 0; i < 12; i++)
		{
			aabb.GetEdge(i, out Vector3 a, out Vector3 b);

			st.AddVertex(a);
			st.AddVertex(b);
		}

		st.SetMaterial(material);
		return st.Commit();
	}

	public void InvalidateBoundCache()
	{
		_cachedGlobalBounds = null;
	}

	public void UpdateBox()
	{
		_selectionBoxMesh.Visible = Target != null;
		_selectionBoxXrayMesh.Visible = Target != null;
		if (Target == null) return;

		var toolMode = CreatorService.Interface.ToolMode;
		Aabb globalBounds;
		bool isDragging = RootGizmos != null && (RootGizmos.HoveringGizmos || RootGizmos.IsDraggingDynamic) &&
			(toolMode == ToolModeEnum.Move || toolMode == ToolModeEnum.Select);

		if (isDragging && _cachedGlobalBounds.HasValue)
		{
			// Fast path: offset the cached bounds
			Vector3 currentPosition = Target.GetGlobalPosition();
			Vector3 positionDelta = currentPosition - _cachedTargetPosition;

			globalBounds = new Aabb(
				_cachedGlobalBounds.Value.Position + positionDelta,
				_cachedGlobalBounds.Value.Size
			);

			_cachedGlobalBounds = globalBounds;
			_cachedTargetPosition = currentPosition;
		}
		else
		{
			// Full recalculation
			globalBounds = Target.CalculateBounds();
			_cachedGlobalBounds = globalBounds;
			_cachedTargetPosition = Target.GetGlobalPosition();
		}

		Vector3 size = globalBounds.Size + Vector3.One * 0.005f;

		Transform3D boxXform = new(
			Basis.FromScale(size),
			globalBounds.GetCenter()
		);

		_selectionBoxMesh.GlobalTransform = boxXform;
		_selectionBoxXrayMesh.GlobalTransform = boxXform;
	}
}
