// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Datamodel.Data;
using Polytoria.Enums;

namespace Polytoria.Datamodel;

[Instantiable]
public partial class UIShadow : Instance
{
	private ShadowLayer[] _layers = [new ShadowLayer()];
	private ShadowPanel[] _panels = [];
	private UIField? _parentView;

	private static readonly ShaderMaterial _multiplyMaterial = GD.Load<ShaderMaterial>("res://resources/materials/shadow_mul.tres");

	private sealed class ShadowPanel
	{
		public Panel Panel = null!;
		public StyleBoxFlat StyleBox = null!;
		public (Color Color, int Size, Vector2 Offset, int Spread, UIField.CornerRadii Corners)? Style;
	}

	[Editable, ScriptProperty]
	public ShadowLayer[] Layers
	{
		get => _layers;
		set
		{
			_layers = value;
			if (_parentView != null && !IsHidden)
				RebuildPanels();
			OnPropertyChanged();
		}
	}

	public override void EnterTree()
	{
		if (Parent is UIField field)
			Setup(field);
		base.EnterTree();
	}

	public override void ExitTree()
	{
		Teardown();
		base.ExitTree();
	}

	public override void PreDelete()
	{
		Teardown();
		base.PreDelete();
	}

	public override void HiddenChanged(bool to)
	{
		if (to)
		{
			Teardown();
		}
		else if (Parent is UIField field)
		{
			Setup(field);
		}
		base.HiddenChanged(to);
	}

	private void Setup(UIField parent)
	{
		if (_panels.Length > 0 && _parentView == parent)
		{
			ApplyAll();
			return;
		}

		Teardown();

		_parentView = parent;
		_parentView.PropertyChanged.Connect(OnParentPropertyChanged);
		_parentView.TransformChanged.Connect(OnParentTransformChanged);

		RebuildPanels();
	}

	private void Teardown()
	{
		ShadowPanel[] oldPanels = _panels;
		_panels = [];

		if (_parentView != null)
		{
			_parentView.PropertyChanged.Disconnect(OnParentPropertyChanged);
			_parentView.TransformChanged.Disconnect(OnParentTransformChanged);
			_parentView = null;
		}

		foreach (ShadowPanel sp in oldPanels)
			sp.Panel.QueueFree();
	}

	private void RebuildPanels()
	{
		if (_parentView == null) return;

		foreach (ShadowPanel sp in _panels)
			sp.Panel.QueueFree();

		int count = _layers.Length;
		_panels = new ShadowPanel[count];

		for (int i = 0; i < count; i++)
		{
			Panel panel = UIField.CreateOverlayPanel();
			panel.ZIndex = -(i + 1);
			StyleBoxFlat sb = new()
			{
				BgColor = new Color(0, 0, 0, 0),
				AntiAliasing = true,
				AntiAliasingSize = 1,
				CornerDetail = 20,
			};
			panel.AddThemeStyleboxOverride("panel", sb);

			BlendModeEnum blendMode = _layers[i].BlendMode;
			switch (blendMode)
			{
				case BlendModeEnum.Mix:
					break;
				case BlendModeEnum.Multiply:
					// special case because Mul doesn't account for alpha
					panel.Material = _multiplyMaterial;
					break;
				default:
					panel.Material = new CanvasItemMaterial
					{
						BlendMode = (CanvasItemMaterial.BlendModeEnum)blendMode
					};
					break;
			}

			_parentView.NodeControl.AddChild(panel);
			_parentView.NodeControl.MoveChild(panel, 0);

			_panels[i] = new ShadowPanel { Panel = panel, StyleBox = sb };
		}

		ApplyAll();
	}

	private void ApplyAll()
	{
		if (_parentView == null || IsHidden || _panels.Length == 0)
			return;

		for (int i = 0; i < _layers.Length && i < _panels.Length; i++)
			ApplyLayerStyle(_panels[i], _layers[i], _parentView.Corners);
	}

	private static void ApplyLayerStyle(ShadowPanel panel, ShadowLayer layer, UIField.CornerRadii corners)
	{
		var style = (layer.Color, Size: Mathf.RoundToInt(layer.Radius), layer.Offset, Spread: Mathf.RoundToInt(layer.Spread), corners);
		if (panel.Style == style) return;
		panel.Style = style;

		StyleBoxFlat sb = panel.StyleBox;
		sb.ShadowSize = style.Size;
		sb.ShadowColor = layer.Color;
		sb.ShadowOffset = layer.Offset;
		sb.SetExpandMarginAll(style.Spread);
		corners.ApplyTo(sb);
	}

	private void OnParentPropertyChanged(string propertyName)
	{
		if (propertyName is "CornerRadius")
			ApplyAll();
	}

	private void OnParentTransformChanged()
	{
		ApplyAll();
	}
}
