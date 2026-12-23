// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Datamodel.Data;

namespace Polytoria.Datamodel;

[Instantiable]
public partial class UIStroke : Instance
{
	private UIScale _thickness;
	private Color _color = new(0, 0, 0);
	private Panel? _strokePanel;
	private Control? _strokedContainer;
	private StyleBoxFlat? _strokeStyleBox;
	private (int Width, Color Color, UIField.CornerRadii Corners) _strokeStyle;

	[Editable, ScriptProperty]
	public UIScale Thickness
	{
		get => _thickness;
		set
		{
			_thickness = value;
			ApplyToParent();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public Color Color
	{
		get => _color;
		set
		{
			_color = value;
			ApplyToParent();
			OnPropertyChanged();
		}
	}

	public override void EnterTree()
	{
		if (Parent is UIField field)
		{
			field.TransformChanged.Connect(OnParentTransformChanged);
			field.PropertyChanged.Connect(OnParentPropertyChanged);
			if (!IsHidden)
				field.OnStrokeControllerEnter();
		}

		ApplyToParent();
		base.EnterTree();
	}

	public override void ExitTree()
	{
		if (Parent is UIField field)
		{
			field.TransformChanged.Disconnect(OnParentTransformChanged);
			field.PropertyChanged.Disconnect(OnParentPropertyChanged);
			if (!IsHidden)
				field.OnStrokeControllerExit();
		}

		CleanupStroke();
		base.ExitTree();
	}

	public override void HiddenChanged(bool to)
	{
		if (Parent is UIField field)
		{
			if (to)
			{
				field.OnStrokeControllerExit();
				CleanupStroke();
			}
			else
			{
				field.OnStrokeControllerEnter();
				ApplyToParent();
			}
		}

		base.HiddenChanged(to);
	}

	private void ApplyToParent()
	{
		if (IsHidden || Parent is not UIField field || field.NodeControl == null)
			return;

		float parentSize = Mathf.Min(field.AbsoluteSize.X, field.AbsoluteSize.Y);
		int width = Mathf.RoundToInt(Mathf.Max(0, _thickness.Compute(parentSize)));
		field.InternalSetStroke(width, _color);

		// Panels draw the border themselves
		if (field.NodeControl is not Panel)
			ApplyStrokeStyle(field, width);
	}

	private void ApplyStrokeStyle(UIField field, int width)
	{
		if (_strokeStyleBox == null)
			_strokeStyleBox = CreateStroke(field);
		else if (_strokeStyle == (width, _color, field.Corners))
			return;

		_strokeStyle = (width, _color, field.Corners);
		_strokeStyleBox.SetBorderWidthAll(width);
		_strokeStyleBox.BorderColor = _color;
		field.Corners.ApplyTo(_strokeStyleBox);
		_strokedContainer?.QueueRedraw();
	}

	private StyleBoxFlat CreateStroke(UIField field)
	{
		StyleBoxFlat styleBox = new()
		{
			AntiAliasing = true,
			AntiAliasingSize = 1,
			CornerDetail = 20,
			DrawCenter = false,
		};

		_strokePanel = UIField.CreateOverlayPanel();
		_strokePanel.ShowBehindParent = false;

		if (field is UIContainer)
		{
			// A container lays the panel out like a child, so it can't show the stroke. It stays because published UIs are laid out around it
			_strokePanel.AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
			_strokedContainer = field.NodeControl;
			_strokedContainer.Draw += DrawContainerStroke;
		}
		else
		{
			_strokePanel.AddThemeStyleboxOverride("panel", styleBox);
		}

		field.NodeControl.AddChild(_strokePanel);
		field.NodeControl.MoveChild(_strokePanel, 0);
		return styleBox;
	}

	private void DrawContainerStroke()
	{
		_strokedContainer!.DrawStyleBox(_strokeStyleBox, new Rect2(Vector2.Zero, _strokedContainer.Size));
	}

	private void CleanupStroke()
	{
		_strokePanel?.QueueFree();
		_strokePanel = null;
		_strokeStyleBox = null;

		if (_strokedContainer != null && GodotObject.IsInstanceValid(_strokedContainer))
		{
			_strokedContainer.Draw -= DrawContainerStroke;
			_strokedContainer.QueueRedraw();
		}
		_strokedContainer = null;
	}

	private void OnParentTransformChanged()
	{
		ApplyToParent();
	}

	private void OnParentPropertyChanged(string propertyName)
	{
		if (propertyName is "CornerRadius" && _strokeStyleBox != null && Parent is UIField field)
			ApplyStrokeStyle(field, _strokeStyle.Width);
	}
}
