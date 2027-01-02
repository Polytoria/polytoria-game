// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Datamodel.Resources;
using Polytoria.Shared;
using static Polytoria.Datamodel.Creator.CreatorAddons;

namespace Polytoria.Creator.UI;

public sealed partial class AddonRibbonButton : Button
{
	public required AddonObject Addon { get; init; }

	private readonly PopupMenu _popup = new();
	private readonly Timer _blinkTimer = new() { OneShot = true, WaitTime = 0.025 };
	private readonly Timer _tooltipTimer = new() { OneShot = true, WaitTime = 0.15 };
	private readonly PanelContainer _tooltip = new() { TopLevel = true, Visible = false, ZIndex = 100, MouseFilter = MouseFilterEnum.Ignore };
	private readonly Label _tooltipTitle = new();
	private readonly Label _tooltipHint = new() { Text = "Right-click for options" };

	private readonly TextureRect _icon = new()
	{
		AnchorRight = 1,
		AnchorBottom = 1,
		OffsetTop = 4,
		OffsetBottom = -20,
		MouseFilter = MouseFilterEnum.Ignore,
		ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
		StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered
	};

	private readonly Label _label = new()
	{
		AnchorTop = 1,
		AnchorRight = 1,
		AnchorBottom = 1,
		GrowVertical = GrowDirection.Begin,
		HorizontalAlignment = HorizontalAlignment.Center,
		VerticalAlignment = VerticalAlignment.Bottom,
		TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
		ClipText = true
	};

	private PTImageAsset? _asset;

	public override void _Ready()
	{
		CustomMinimumSize = new(62, 0);
		FocusMode = FocusModeEnum.None;
		AddChild(_icon);
		AddChild(_label);
		AddChild(_popup);
		AddChild(_blinkTimer);
		SetupTooltip();

		_blinkTimer.Timeout += () => Modulate = Colors.White;

		_popup.IndexPressed += index => Addon.ToolItems[(int)index].Pressed.Invoke();

		// Popup borrows the input when opened, so we have to listen to it for a 2nd right-click that closes it
		_popup.WindowInput += @event =>
		{
			if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true }) _popup.Hide();
		};

		Pressed += () =>
		{
			// Blink on press
			Modulate = new(0.5f, 0.5f, 0.5f);
			_blinkTimer.Start();

			Addon.Pressed.Invoke();
		};
		GuiInput += @event =>
		{
			if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true }) ShowToolItems();
		};
	}

	private void ShowToolItems()
	{
		if (Addon.ToolItems.Count == 0) return;
		HideTooltip();

		_popup.Clear();
		foreach (AddonToolItem item in Addon.ToolItems)
		{
			_popup.AddItem(item.Text);
		}

		Rect2 rect = GetScreenTransform() * new Rect2(Vector2.Zero, Size);
		_popup.ResetSize();
		_popup.Popup(new((Vector2I)new Vector2(rect.Position.X, rect.End.Y), Vector2I.Zero));
	}

	public override void _Process(double delta) => MoveTooltip();

	private void SetupTooltip()
	{
		_tooltipTitle.AddThemeColorOverride("font_color", new(0.8f, 0.8f, 0.8f));
		_tooltipHint.AddThemeColorOverride("font_color", new(0.5f, 0.5f, 0.5f));

		// Tooltip's panel style
		StyleBoxFlat panel = new()
		{
			BgColor = new(0.149f, 0.149f, 0.149f),
			BorderColor = new(0.212f, 0.212f, 0.212f),
			ContentMarginLeft = 8,
			ContentMarginTop = 4,
			ContentMarginRight = 8,
			ContentMarginBottom = 4
		};
		panel.SetBorderWidthAll(2);
		panel.SetCornerRadiusAll(6);
		_tooltip.AddThemeStyleboxOverride("panel", panel);

		VBoxContainer lines = new() { MouseFilter = MouseFilterEnum.Ignore };
		lines.AddChild(_tooltipTitle);
		lines.AddChild(_tooltipHint);
		_tooltip.AddChild(lines);
		AddChild(_tooltip);
		AddChild(_tooltipTimer);
		SetProcess(false);

		MouseEntered += () => _tooltipTimer.Start();
		MouseExited += HideTooltip;
		_tooltipTimer.Timeout += ShowTooltip;
		_popup.PopupHide += () =>
		{
			if (GetGlobalRect().HasPoint(GetGlobalMousePosition())) _tooltipTimer.Start();
		};
	}

	private void ShowTooltip()
	{
		_tooltipHint.Visible = Addon.ToolItems.Count > 0;
		_tooltip.Show();
		_tooltip.ResetSize();
		MoveTooltip();
		SetProcess(true);
	}

	private void HideTooltip()
	{
		_tooltipTimer.Stop();
		_tooltip.Hide();
		SetProcess(false);
	}

	private void MoveTooltip()
	{
		Vector2 position = GetGlobalMousePosition() + new Vector2(12, 16);
		_tooltip.GlobalPosition = position.Min(GetViewportRect().Size - _tooltip.Size);
	}

	public void Refresh()
	{
		_label.Text = _tooltipTitle.Text = Addon.AddonName;
		_tooltip.ResetSize();

		_asset?.ResourceLoaded -= SetIcon;
		_asset = Addon.AddonIcon;
		_asset?.ResourceLoaded += SetIcon;

		SetIcon(_asset?.Resource);
	}

	public override void _ExitTree()
	{
		_asset?.ResourceLoaded -= SetIcon;
	}

	private void SetIcon(Resource? resource)
	{
		_icon.Texture = resource as Texture2D ?? Globals.LoadUIIcon("settings");
	}
}
