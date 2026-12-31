// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Datamodel;
using Polytoria.Datamodel.Creator;
using System;
using System.Collections.Generic;
using static Polytoria.Datamodel.Creator.CreatorAddons;

namespace Polytoria.Creator.UI;

public sealed partial class Ribbon : PanelContainer
{
	public static Ribbon Singleton { get; private set; } = null!;

	[Export]
	private ButtonGroup _ribbonGroup = null!;

	private Control _container = null!;
	private Control _addonList = null!;
	private readonly Dictionary<AddonObject, AddonRibbonButton> _addonButtons = [];

	public Ribbon()
	{
		Singleton = this;
	}

	public override void _Ready()
	{
		_container = GetNode<HBoxContainer>("Buttons");
		_addonList = _container.GetNode<HBoxContainer>("Addons/List");

		Button colorButton = _container.GetNode<Button>("Color");
		Control paintColorView = _container.GetNode<Control>("Paint/Color");
		Button materialButton = _container.GetNode<Button>("Material");
		Button insertButton = _container.GetNode<Button>("Insert");

		StyleBoxFlat colorPreview = (StyleBoxFlat)colorButton.GetNode<Panel>("Preview").GetThemeStylebox("panel");
		colorButton.Pressed += () =>
		{
			ColorPicker.Singleton.SwitchTo(colorButton, colorPreview.BgColor, value =>
			{
				colorPreview.BgColor = value;
				paintColorView.Modulate = value;
				CreatorService.Interface.TargetPartColor = value;
			});
		};

		TextureRect materialPreview = materialButton.GetNode<TextureRect>("Preview/Texture");

		PopupPanel materialPopup = materialButton.GetNode<PopupPanel>("Popup");
		Control materialPopupSpawn = materialButton.GetNode<Control>("PopupSpawn");
		ItemList materialContainer = materialPopup.GetNode<ItemList>("Container");

		foreach (string name in Enum.GetNames<Part.PartMaterialEnum>())
		{
			string previewPath = "res://assets/textures/parts/".PathJoin(name).PathJoin("albedo.jpg");
			Texture2D? previewTex = null;
			if (ResourceLoader.Exists(previewPath))
			{
				previewTex = GD.Load<Texture2D>(previewPath);
			}
			materialContainer.AddItem(name, previewTex);
		}
		materialContainer.ItemSelected += idx =>
		{
			materialPreview.Texture = materialContainer.GetItemIcon((int)idx);
			string materialName = materialContainer.GetItemText((int)idx);
			if (Enum.TryParse(typeof(Part.PartMaterialEnum), materialName, out object? PartMaterialEnum))
			{
				CreatorService.Interface.TargetPartMaterial = (Part.PartMaterialEnum)PartMaterialEnum;
			}
		};

		materialButton.Pressed += () =>
		{
			Rect2I rect = new()
			{
				Position = (Vector2I)materialPopupSpawn.GlobalPosition,
				Size = materialPopup.Size
			};
			materialPopup.Popup(rect);
		};
		materialContainer.Select(0);

		insertButton.Pressed += () =>
		{
			CreatorService.Interface.OpenInsertMenu();
		};

		_ribbonGroup.Pressed += OnRibbonChanged;
	}

	public override void _UnhandledKeyInput(InputEvent @event)
	{
		if (@event.IsActionPressed("tool_select"))
		{
			_container.GetNode<Button>("Select").ButtonPressed = true;
		}
		else if (@event.IsActionPressed("tool_move"))
		{
			_container.GetNode<Button>("Move").ButtonPressed = true;
		}
		else if (@event.IsActionPressed("tool_rotate"))
		{
			_container.GetNode<Button>("Rotate").ButtonPressed = true;
		}
		else if (@event.IsActionPressed("tool_scale"))
		{
			_container.GetNode<Button>("Scale").ButtonPressed = true;
		}
		base._UnhandledKeyInput(@event);
	}

	public void UpdateAddonButton(AddonObject addon)
	{
		if (!_addonButtons.TryGetValue(addon, out AddonRibbonButton? button))
		{
			_addonButtons[addon] = button = new() { Addon = addon };
			_addonList.AddChild(button);
		}
		button.Refresh();
	}

	public void RemoveAddonButton(AddonObject addon)
	{
		if (_addonButtons.Remove(addon, out AddonRibbonButton? button))
		{
			button.QueueFree();
		}
	}

	private void OnRibbonChanged(BaseButton rawBtn)
	{
		RibbonToolButton btn = (RibbonToolButton)rawBtn;
		CreatorService.Interface.ToolMode = btn.ToolMode;
		switch (btn.ToolMode)
		{
			case ToolModeEnum.Paint:
			case ToolModeEnum.Brush:
				World.Current?.Container?.GrabFocus();
				break;
		}
	}
}
