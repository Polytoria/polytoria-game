// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Shared;

namespace Polytoria.Datamodel;

[Instantiable]
public partial class GUI3D : Dynamic
{
	private readonly StandardMaterial3D _material = new();
	private MeshInstance3D _mesh = null!;

	private bool _shaded = true;
	private bool _faceCamera = false;
	private bool _transparent = false;

	private bool _mouseInArea = false;
	private Vector2? _lastPos;

	private Vector2I? _canvasSize;

	private SubViewport _subViewport = null!;
	private PlaneMesh _plane = null!;
	private Area3D _area = null!;

	// Only visible panels are on this layer, so hidden panels and the touch areas of parts and players do not cover a panel
	private const int PanelLayer = 32;

	private static readonly Vector3[] _areaCorners = [new(0.5f, 0.5f, 0), new(0.5f, -0.5f, 0), new(-0.5f, 0.5f, 0), new(-0.5f, -0.5f, 0)];

	[Editable, ScriptProperty]
	public bool Shaded
	{
		get => _shaded;
		set
		{
			_shaded = value;
			_material.ShadingMode = value ? BaseMaterial3D.ShadingModeEnum.PerPixel : BaseMaterial3D.ShadingModeEnum.Unshaded;
			OnPropertyChanged();
		}
	}


	[Editable, ScriptProperty]
	public bool FaceCamera
	{
		get => _faceCamera;
		set
		{
			_faceCamera = value;
			_material.BillboardMode = value ? BaseMaterial3D.BillboardModeEnum.Enabled : BaseMaterial3D.BillboardModeEnum.Disabled;
			UpdateSize();
			if (!value) _area.Basis = Basis.FromScale(NodeSize);
			SetProcess(value);
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public bool Transparent
	{
		get => _transparent;
		set
		{
			_transparent = value;
			_material.Transparency = value ? BaseMaterial3D.TransparencyEnum.Alpha : BaseMaterial3D.TransparencyEnum.Disabled;
			_subViewport.TransparentBg = value;
			OnPropertyChanged();
		}
	}

	[ScriptProperty]
	public Vector2 AbsoluteSize => _subViewport.Size;

	public override Node CreateGDNode()
	{
		Node gui3D = Globals.LoadNetworkedObjectScene("GUI3D")!;
		_subViewport = new() { HandleInputLocally = false };
		_area = gui3D.GetNode<Area3D>("Area3D");
		_area.SetCollisionLayerValue(PanelLayer, true);
		gui3D.AddChild(_subViewport);
		return gui3D;
	}

	public override void InitGDNode()
	{
		SlotNode = _subViewport;
		base.InitGDNode();
	}

	public override void Init()
	{
		_material.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
		_mesh = GDNode.GetNode<MeshInstance3D>("Mesh");
		_plane = (PlaneMesh)_mesh.Mesh;
		_mesh.MaterialOverride = _material;
		_material.AlbedoTexture = _subViewport.GetTexture();

		Shaded = true;
		FaceCamera = false;
		Transparent = false;

		_area.MouseEntered += OnAreaMouseEnter;

		base.Init();
	}

	public override void Ready()
	{
		UpdateCanvasSize();
		base.Ready();
	}

	private void UpdateCanvasSize()
	{
		// Sizes taken from a transform are slightly off, the margin keeps the canvas from losing a pixel over that
		Vector2I canvasSize = new Vector2I((int)(NodeSize.X * 512 + 0.01f), (int)(NodeSize.Y * 512 + 0.01f)).Clamp(Vector2I.Zero, new(16384, 16384));
		if (_canvasSize == canvasSize) return;

		_canvasSize = canvasSize;
		_subViewport.Size = canvasSize;

		foreach (Instance item in Children)
		{
			if (item is UIField field) field.QueueRecomputeTransform();
		}
	}

	public override void PreDelete()
	{
		_area.MouseEntered -= OnAreaMouseEnter;
		base.PreDelete();
	}

	public override void HiddenChanged(bool to)
	{
		_area.SetCollisionLayerValue(PanelLayer, !to);
		base.HiddenChanged(to);
	}

	public override void EnterTree()
	{
		Root.Input.GodotInputEvent += OnInput;
		base.EnterTree();
	}

	public override void ExitTree()
	{
		Root.Input.GodotInputEvent -= OnInput;
		base.ExitTree();
	}

	public void OnInput(InputEvent @event)
	{
		if (_mouseInArea)
		{
			GDNode.GetViewport().SetInputAsHandled();
			if (@event is InputEventMouse m)
			{
				HandleMouse(m);
			}
			else
			{
				_subViewport.PushInput(@event);
			}
		}
	}

	private void HandleMouse(InputEventMouse @event)
	{
		Vector3? pre = FindMouse(@event.GlobalPosition);
		if (pre == null)
		{
			_mouseInArea = false;
			_lastPos = null;
			return;
		}

		Vector3 mousePos3D = pre.Value;
		mousePos3D = _area.GlobalTransform.AffineInverse() * mousePos3D;

		Vector2 mousePos2D = new(mousePos3D.X, mousePos3D.Y);
		Vector2 viewportPos = new(Mathf.Remap(mousePos2D.X, 0.5f, -0.5f, 0, AbsoluteSize.X), Mathf.Remap(mousePos2D.Y, 0.5f, -0.5f, 0, AbsoluteSize.Y));

		// Other listeners get the same event object
		InputEventMouse localEvent = (InputEventMouse)@event.Duplicate();
		localEvent.Position = viewportPos;
		localEvent.GlobalPosition = viewportPos;

		if (_lastPos == null)
		{
			_lastPos = viewportPos;
		}

		if (localEvent is InputEventMouseMotion em)
		{
			em.Relative = viewportPos - _lastPos.Value;
		}

		_lastPos = viewportPos;
		_subViewport.PushInput(localEvent);
	}

	private void OnAreaMouseEnter()
	{
		_mouseInArea = true;
	}

	// https://github.com/godotengine/godot-demo-projects/blob/3.5-9e68af3/viewport/gui_in_3d/gui_3d.gd#L61
	private Vector3? FindMouse(Vector2 globalPosition)
	{
		Camera3D? camera = Globals.Singleton.GetViewport().GetCamera3D();
		if (camera == null) return null;

		Vector3 from = camera.ProjectRayOrigin(globalPosition);
		float dist = FindFurtherDistanceTo(camera.GlobalPosition);
		Vector3 to = from + camera.ProjectRayNormal(globalPosition) * dist;

		PhysicsDirectSpaceState3D spaceState = Root.World3D.DirectSpaceState;
		PhysicsRayQueryParameters3D query = PhysicsRayQueryParameters3D.Create(from, to);
		query.CollisionMask = 1u << (PanelLayer - 1);
		query.CollideWithAreas = true;
		query.CollideWithBodies = false;

		Godot.Collections.Dictionary result = spaceState.IntersectRay(query);

		// Another panel in front takes the mouse
		if (result.Count == 0 || (ulong)result["collider_id"] != _area.GetInstanceId()) return null;

		return (Vector3)result["position"];
	}

	private float FindFurtherDistanceTo(Vector3 origin)
	{
		// Get the furthest distance between the camera and collision to avoid raycasting too far or too short
		float farDist = 0;

		foreach (Vector3 corner in _areaCorners)
		{
			farDist = Mathf.Max(farDist, origin.DistanceTo(_area.ToGlobal(corner)));
		}

		// A ray that ends exactly on the corner would miss it
		return farDist + 0.1f;
	}

	internal override void OnNodeSizeChanged(Vector3 newSize)
	{
		_mesh.Scale = newSize;
		_area.Scale = newSize;
		if (IsPropReady) UpdateCanvasSize();
		base.OnNodeSizeChanged(newSize);
	}

	// A panel that is resized later keeps this size while it faces the camera, published worlds are built around that
	private void UpdateSize()
	{
		if (FaceCamera)
		{
			_plane.Size = new(NodeSize.X, NodeSize.Y);
		}
		else
		{
			_plane.Size = Vector2.One;
		}
	}

	public override void Process(double delta)
	{
		base.Process(delta);

		Camera3D? cam = Globals.Singleton.GetViewport().GetCamera3D();

		if (cam == null)
			return;

		// The billboard faces the camera with its +Z side, the area with its -Z side
		Basis view = cam.GlobalBasis.Orthonormalized();
		_area.GlobalBasis = new Basis(-view.X, view.Y, -view.Z) * Basis.FromScale(new(_plane.Size.X, _plane.Size.Y, NodeSize.Z));
	}
}
