// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
#if CREATOR
using Polytoria.Datamodel.Creator;
#endif
using Polytoria.Scripting;
using Polytoria.Shared;
using System;
using System.Collections.Generic;

namespace Polytoria.Datamodel;

[Instantiable]
public partial class UIField : Instance
{
	internal Control NodeControl = null!;
	internal StyleBoxFlat _styleBox = new()
	{
		AntiAliasing = true,
		AntiAliasingSize = 1,
		CornerDetail = 20,
		BorderColor = Colors.Black,
	};
	// What the style box holds, it notifies its controls on every write even if the value stays the same
	private CornerRadii _styleBoxCorners;
	private int _styleBoxBorderWidth;
	private Color _styleBoxBorderColor = Colors.Black;
	private Panel? _bgPanel;
	private Vector2 _positionOffset = new(0, 0);
	private Vector2 _positionRelative = new(0.5f, 0.5f);
	private Vector2 _sizeOffset = new(100, 100);
	private Vector2 _sizeRelative = new(0, 0);
	private Vector2 _pivotPoint = new(0.5f, 0.5f);
	private Vector2 _scale = new(1f, 1f);
	private float _rotation = 0;
	private bool _clipDescendants = false;
	private bool _queuedRecomputeTransform = false;
	private bool _inLayoutQueue = false;
	private MaskModeEnum _maskModeEnum = MaskModeEnum.Disabled;
	private bool _ignoreMouse = false;
	private int _zIndex = 0;

	internal bool OverrideAbsSize;
	internal Vector2 OverrideAbsSizeTo;
	internal bool OverrideParentCheck = false;

	private bool _visible = true;
	[Editable, ScriptProperty]
	public Vector2 PositionOffset
	{
		get => _positionOffset;
		set
		{
			_positionOffset = value;
			QueueRecomputeTransform();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public Vector2 PositionRelative
	{
		get => _positionRelative;
		set
		{
			_positionRelative = value;
			QueueRecomputeTransform();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public float Rotation
	{
		get => _rotation;
		set
		{
			_rotation = value;
			QueueRecomputeTransform();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public Vector2 SizeOffset
	{
		get => _sizeOffset;
		set
		{
			_sizeOffset = value;
			QueueRecomputeTransform();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public Vector2 SizeRelative
	{
		get => _sizeRelative;
		set
		{
			_sizeRelative = value;
			QueueRecomputeTransform();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public bool ClipDescendants
	{
		get => _clipDescendants;
		set
		{
			_clipDescendants = value;
			NodeControl.ClipContents = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public Vector2 PivotPoint
	{
		get => _pivotPoint;
		set
		{
			_pivotPoint = value;
			QueueRecomputeTransform();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public Vector2 Scale
	{
		get => _scale;
		set
		{
			_scale = value;
			NodeControl.Scale = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public bool Visible
	{
		get => _visible;
		set
		{
			_visible = value;
			RecomputeVisible();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public MaskModeEnum MaskMode
	{
		get => _maskModeEnum;
		set
		{
			_maskModeEnum = value;
			NodeControl.ClipChildren = value switch
			{
				MaskModeEnum.Disabled => Control.ClipChildrenMode.Disabled,
				MaskModeEnum.ClipOnly => Control.ClipChildrenMode.Only,
				MaskModeEnum.ClipAndDraw => Control.ClipChildrenMode.AndDraw,
				_ => Control.ClipChildrenMode.Disabled,
			};
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public bool IgnoreMouse
	{
		get => _ignoreMouse;
		set
		{
			_ignoreMouse = value;
			OnPropertyChanged();
			NodeControl.MouseFilter = value ? Control.MouseFilterEnum.Ignore : Control.MouseFilterEnum.Stop;
		}
	}

	[Editable, ScriptProperty]
	public int ZIndex
	{
		get => _zIndex;
		set
		{
			_zIndex = value;
			NodeControl.ZIndex = value;
			OnPropertyChanged();
		}
	}

	[ScriptProperty] public Vector2 AbsolutePosition => NodeControl.GlobalPosition;
	[ScriptProperty] public Vector2 AbsoluteSize => OverrideAbsSize ? OverrideAbsSizeTo : NodeControl.Size;

	[ScriptProperty] public PTSignal MouseEnter { get; private set; } = new();
	[ScriptProperty] public PTSignal MouseExit { get; private set; } = new();

	[ScriptProperty] public PTSignal MouseDown { get; private set; } = new();
	[ScriptProperty] public PTSignal MouseUp { get; private set; } = new();
	[ScriptProperty] public PTSignal TransformChanged { get; private set; } = new();
	[ScriptProperty] public PTSignal VisibilityChanged { get; private set; } = new();

	[ScriptProperty] public bool IsVisibleInTree => NodeControl.IsVisibleInTree();

	internal bool IsParentedToUI = false;
	internal bool IsParentedToCreatorGUI = false;

	private Rect2 _oldRect;
	private bool _oldVisible;

	private static List<UIField> _layoutQueue = [];
	private static List<UIField> _spareLayoutQueue = [];
	private static readonly Stack<List<UIField>> _layoutLists = new();

	public override Node CreateGDNode()
	{
		return Globals.LoadNetworkedObjectScene(ClassName)!;
	}

	public override void InitGDNode()
	{
		NodeControl = (Control)GDNode;
		base.InitGDNode();
	}

	public override void EnterTree()
	{
		// Hide if not in GUI related class
		if (Parent is not PlayerGUI and not UIField and not GUI and not GUI3D)
		{
			IsParentedToUI = false;
		}
		else
		{
			IsParentedToUI = true;
		}
#if CREATOR
		IsParentedToCreatorGUI = IsDescendantOfClass<CreatorGUI>();
		if (!IsParentedToCreatorGUI)
		{
			NodeControl.MouseFilter = IgnoreMouse ? Control.MouseFilterEnum.Ignore : Control.MouseFilterEnum.Pass;
			NodeControl.FocusMode = Control.FocusModeEnum.Click;
		}
#endif
		QueueRecomputeTransform();
		// The container arranges its new child later, lay out again after that
		if (Parent is UIContainer) Callable.From(QueueRecomputeTransform).CallDeferred();
		RecomputeVisible();
		base.EnterTree();
	}

	internal ControllerState? _controllerState;

	private const string CornerRadiusPropName = "CornerRadius";

	internal void OnCornerControllerEnter()
	{
		_controllerState ??= new();
		if (_controllerState.CornerCount++ == 0)
		{
			_controllerState.SavedCorners = _styleBoxCorners;
		}
	}

	internal void OnCornerControllerExit()
	{
		if (_controllerState == null) return;
		if (--_controllerState.CornerCount > 0) return;
		SetStyleBoxCorners(_controllerState.SavedCorners);
		SyncCornerPanel();
		OnPropertyChanged(CornerRadiusPropName, syncToNet: false);
	}

	private const string BorderWidthPropName = "BorderWidth";
	private const string BorderColorPropName = "BorderColor";

	internal void OnStrokeControllerEnter()
	{
		_controllerState ??= new();
		if (_controllerState.StrokeCount++ == 0)
		{
			_controllerState.SavedBorderWidth = _styleBoxBorderWidth;
			_controllerState.SavedBorderColor = _styleBoxBorderColor;
		}
	}

	internal void OnStrokeControllerExit()
	{
		if (_controllerState == null) return;
		if (--_controllerState.StrokeCount > 0) return;
		SetStyleBoxBorderWidth(_controllerState.SavedBorderWidth);
		SetStyleBoxBorderColor(_controllerState.SavedBorderColor);
		OnPropertyChanged(BorderWidthPropName, syncToNet: false);
		OnPropertyChanged(BorderColorPropName, syncToNet: false);
	}

	internal int CornerControllerCount => _controllerState?.CornerCount ?? 0;
	internal int StrokeControllerCount => _controllerState?.StrokeCount ?? 0;

	internal CornerRadii Corners => _styleBoxCorners;

	protected void SetCornerRadius(int radius)
	{
		if (CornerControllerCount == 0)
			SetStyleBoxCorners(new(radius));
		else
			_controllerState!.SavedCorners = new(radius);
	}

	protected void SetBorderWidth(int width)
	{
		if (StrokeControllerCount == 0)
			SetStyleBoxBorderWidth(width);
		else
			_controllerState!.SavedBorderWidth = width;
	}

	protected void SetBorderColor(Color color)
	{
		if (StrokeControllerCount == 0)
			SetStyleBoxBorderColor(color);
		else
			_controllerState!.SavedBorderColor = color;
	}

	private void SetStyleBoxCorners(CornerRadii corners)
	{
		if (_styleBoxCorners == corners) return;
		_styleBoxCorners = corners;
		corners.ApplyTo(_styleBox);
	}

	private void SetStyleBoxBorderWidth(int width)
	{
		if (_styleBoxBorderWidth == width) return;
		_styleBoxBorderWidth = width;
		_styleBox.SetBorderWidthAll(width);
	}

	private void SetStyleBoxBorderColor(Color color)
	{
		if (_styleBoxBorderColor == color) return;
		_styleBoxBorderColor = color;
		_styleBox.BorderColor = color;
	}

	internal void InternalSetRotation(float degrees)
	{
		_rotation = degrees;
		NodeControl.Rotation = Mathf.DegToRad(degrees);
	}

	internal void InternalSetAllCorners(float tl, float tr, float bl, float br)
	{
		SetStyleBoxCorners(new(Mathf.RoundToInt(tl), Mathf.RoundToInt(tr), Mathf.RoundToInt(bl), Mathf.RoundToInt(br)));
		SyncCornerPanel();
		OnPropertyChanged(CornerRadiusPropName, syncToNet: false);
	}

	internal void InternalSetStroke(int width, Color color)
	{
		// On other nodes the stroke draws the border itself
		if (NodeControl is Panel)
		{
			SetStyleBoxBorderWidth(width);
			SetStyleBoxBorderColor(color);
		}
		OnPropertyChanged(BorderWidthPropName, syncToNet: false);
		OnPropertyChanged(BorderColorPropName, syncToNet: false);
	}

	internal static Panel CreateOverlayPanel()
	{
		return new Panel
		{
			MouseFilter = Control.MouseFilterEnum.Ignore,
			ShowBehindParent = true,
			AnchorLeft = 0,
			AnchorRight = 1,
			AnchorTop = 0,
			AnchorBottom = 1,
		};
	}

	private void SyncCornerPanel()
	{
		if (NodeControl == null) return;
		if (NodeControl is Panel or TextureRect) return;

		bool hasCorners = _styleBoxCorners.TopLeft > 0
			|| _styleBoxCorners.TopRight > 0
			|| _styleBoxCorners.BottomLeft > 0
			|| _styleBoxCorners.BottomRight > 0;

		if (hasCorners && _bgPanel == null)
		{
			_bgPanel = CreateOverlayPanel();
			_bgPanel.AddThemeStyleboxOverride("panel", _styleBox);
			NodeControl.AddChild(_bgPanel);
			NodeControl.MoveChild(_bgPanel, 0);
		}
		else if (!hasCorners && _bgPanel != null)
		{
			_bgPanel.QueueFree();
			_bgPanel = null;
		}
	}

	public override void Init()
	{
		if (NodeControl is Panel)
			NodeControl.AddThemeStyleboxOverride("panel", _styleBox);

		NodeControl.MouseEntered += OnMouseEntered;
		NodeControl.MouseExited += OnMouseExited;
		NodeControl.GuiInput += GuiInput;

		NodeControl.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
		NodeControl.SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter;

		IgnoreMouse = false;

		base.Init();
	}

	public override void PreDelete()
	{
		_bgPanel?.QueueFree();
		_bgPanel = null;
		NodeControl.MouseEntered -= OnMouseEntered;
		NodeControl.MouseExited -= OnMouseExited;
		NodeControl.GuiInput -= GuiInput;
		base.PreDelete();
	}

	public override void Ready()
	{
		QueueRecomputeTransform();
		Callable.From(() =>
		{
			if (IsDeleted) return;
			RunQueuedRecomputeTransform();
			RecomputeVisible();
			// Containers arrange their children later this frame, lay out again to report where everything ended up
			if (this is UIContainer || Parent is UIContainer) Callable.From(QueueRecomputeTransform).CallDeferred();
		}).CallDeferred();
		base.Ready();
	}

	private void GuiInput(InputEvent @event)
	{
		if (@event is InputEventMouseButton btn && btn.ButtonIndex == MouseButton.Left)
		{
			if (btn.Pressed)
			{
				MouseDown.Invoke();
#if CREATOR
				if (!IsParentedToCreatorGUI)
				{
					if (!IsMouseOverChildUIField())
					{
						if (Root.CreatorContext?.Selections.HasSelected(this) != true)
						{
							Root.CreatorContext?.Selections.SelectOnly(this);
						}
						NodeControl.AcceptEvent();
					}
				}
#endif
			}
			else
			{
				MouseUp.Invoke();
			}
		}

		if (@event is InputEventScreenTouch touch)
		{
			if (touch.Pressed)
			{
				MouseDown.Invoke();
			}
			else
			{
				MouseUp.Invoke();
			}

			NodeControl.AcceptEvent();
			return;
		}
	}

	private bool IsMouseOverChildUIField()
	{
		if (NodeControl == null) return false;
		Vector2 mousePos = NodeControl.GetGlobalMousePosition();
		foreach (Instance child in GetChildren())
		{
			if (child is UIField { IsHidden: false } uiChild)
			{
				if (uiChild.NodeControl.GetGlobalRect().HasPoint(mousePos))
					return true;
			}
		}
		return false;
	}

	internal void QueueRecomputeTransform()
	{
		_queuedRecomputeTransform = true;
		if (_inLayoutQueue) return;
		_inLayoutQueue = true;
		_layoutQueue.Add(this);
	}

	internal static void FlushLayoutUpdates()
	{
		if (_layoutQueue.Count == 0) return;

		// Fields queued by handlers during the flush wait for the next one
		List<UIField> pending = _layoutQueue;
		_layoutQueue = _spareLayoutQueue;
		_spareLayoutQueue = pending;

		foreach (UIField field in pending)
		{
			field._inLayoutQueue = false;
			try
			{
				field.RunQueuedRecomputeTransform();
			}
			catch (Exception ex)
			{
				PT.PrintErr(ex);
			}
		}
		pending.Clear();
	}

	private void RunQueuedRecomputeTransform()
	{
		if (IsDeleted || !_queuedRecomputeTransform) return;

		// A layout covers all descendants, so start at the topmost field waiting for one
		UIField topmost = this;
		for (UIField? field = this; field != null; field = field.Parent as UIField)
		{
			if (field._queuedRecomputeTransform) topmost = field;
		}
		topmost.RecomputeTransform();
	}

	private void OnMouseEntered()
	{
		MouseEnter.Invoke();
	}
	private void OnMouseExited()
	{
		if (NodeControl.HasFocus())
		{
			NodeControl.ReleaseFocus();
		}
		MouseExit.Invoke();
	}

	/// <summary>
	/// Lays out this field and all fields below it
	/// </summary>
	internal void RecomputeTransform()
	{
		// TransformChanged handlers can start another layout, so each one has its own list
		List<UIField> fields = _layoutLists.TryPop(out List<UIField>? unused) ? unused : [];
		try
		{
			Measure(fields);

			// Place everything first, a handler can read the rect of any field
			foreach (UIField field in fields)
			{
				if (!field.IsDeleted) field.Place();
			}
			foreach (UIField field in fields)
			{
				if (!field.IsDeleted) field.NotifyTransformChanged();
			}
		}
		finally
		{
			fields.Clear();
			_layoutLists.Push(fields);
		}
	}

	private void Measure(List<UIField> fields)
	{
		fields.Add(this);
		_queuedRecomputeTransform = false;

		Vector2 parentSize = GetParentSize();
		Vector2 size = _sizeOffset + (parentSize * _sizeRelative);

		foreach (Instance child in Children)
		{
			if (child is UIAspectRatioRestraint restraint)
			{
				size = restraint.Constrain(size, parentSize);
				break;
			}
		}

		if (!OverrideAbsSize || OverrideAbsSizeTo != size)
		{
			NodeControl.CustomMinimumSize = size;
			OverrideAbsSizeTo = size;
			OverrideAbsSize = true;
		}

		foreach (Instance child in Children)
		{
			if (child is UIField { IsDeleted: false } field) field.Measure(fields);
		}
	}

	private void Place()
	{
		Vector2 size = AbsoluteSize;

		// Always written, a container keeps a size it had to grow to
		NodeControl.Size = size;
		NodeControl.PivotOffsetRatio = _pivotPoint;

		if (Parent is not UIContainer)
		{
			NodeControl.Position = _positionOffset + (GetParentSize() * _positionRelative) - (_pivotPoint * size);
			NodeControl.Rotation = Mathf.DegToRad(_rotation);
		}
	}

	private void NotifyTransformChanged()
	{
		Rect2 curTransform = NodeControl.GetGlobalRect();

		if (_oldRect != curTransform)
		{
			_oldRect = curTransform;
			TransformChanged.Invoke();
		}
	}

	private Vector2 GetParentSize()
	{
		return Parent switch
		{
			UIField field => field.AbsoluteSize,
			GUI gui => gui.AbsoluteSize,
			GUI3D g3D => g3D.AbsoluteSize,
			_ => Vector2.Zero
		};
	}

	internal void RecomputeVisible()
	{
		if (!IsHidden && (IsParentedToUI || OverrideParentCheck))
		{
			NodeControl.Visible = _visible;
		}
		else
		{
			NodeControl.Visible = false;
		}
		if (!NodeControl.Visible && NodeControl.HasFocus())
		{
			NodeControl.ReleaseFocus();
		}

		if (_oldVisible != NodeControl.Visible)
		{
			_oldVisible = NodeControl.Visible;
			VisibilityChanged.Invoke();
		}
	}

	public override void HiddenChanged(bool to)
	{
		RecomputeVisible();
		base.HiddenChanged(to);
	}

	[ScriptEnum("UIMaskMode")]
	public enum MaskModeEnum
	{
		Disabled,
		ClipOnly,
		ClipAndDraw
	}

	internal sealed class ControllerState
	{
		public int CornerCount;
		public int StrokeCount;
		public CornerRadii SavedCorners;
		public int SavedBorderWidth;
		public Color SavedBorderColor;
	}

	internal readonly record struct CornerRadii(int TopLeft, int TopRight, int BottomLeft, int BottomRight)
	{
		public CornerRadii(int radius) : this(radius, radius, radius, radius) { }

		public void ApplyTo(StyleBoxFlat styleBox)
		{
			if (TopLeft == TopRight && TopLeft == BottomLeft && TopLeft == BottomRight)
			{
				styleBox.SetCornerRadiusAll(TopLeft);
				return;
			}
			styleBox.CornerRadiusTopLeft = TopLeft;
			styleBox.CornerRadiusTopRight = TopRight;
			styleBox.CornerRadiusBottomLeft = BottomLeft;
			styleBox.CornerRadiusBottomRight = BottomRight;
		}
	}
}
