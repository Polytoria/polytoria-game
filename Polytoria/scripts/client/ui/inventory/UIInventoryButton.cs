// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Shared.Misc;

namespace Polytoria.Client.UI;

public partial class UIInventoryButton : Button
{
	[Export] public UIInventory InventoryUI { get; set; } = null!;

	public CoreUIRoot CoreUI = null!;

	public override void _Ready()
	{
		Toggled += OnToggled;
	}

	internal void OnToggled(bool toggleOn)
	{
		if (!CoreUI.Service.UseBackpack) return;
		if (toggleOn)
		{
			InventoryUI.OpenBackpack();
		}
		else
		{
			InventoryUI.CloseBackpack();
		}
	}

	public override void _UnhandledInput(InputEvent @event)
	{
		if (@event is InputEventMouseMotion) return;
		if (@event.IsActionPressed(InputActions.ToggleBackpack) && CoreUI.Service.UseBackpack && !CoreUI.Root.Input.IsPromptKey(@event))
		{
			SetPressedNoSignal(!ButtonPressed);
		}
		base._UnhandledInput(@event);
	}
}
