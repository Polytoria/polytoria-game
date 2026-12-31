// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Attributes;
using Polytoria.Client.Settings;
using Polytoria.Client.UI;
using Polytoria.Scripting;
using System.Threading.Tasks;

namespace Polytoria.Datamodel.Services;

[Static("CoreUI")]
public sealed partial class CoreUIService : Instance
{
	private const string CoreUIPath = "res://scenes/client/ui/core_ui.tscn";

	public CoreUIRoot CoreUI = null!;

	public PTSignal CtrlLockCursorChanged { get; } = new();

	[ScriptProperty]
	public static float TopInset => 80;

	[Editable, ScriptProperty]
	public CtrlLockCursorEnum CtrlLockCursor
	{
		get;
		set
		{
			field = value;
			RefreshCoreUIsVisibility();
			OnPropertyChanged();
			CtrlLockCursorChanged.Invoke();
		}
	} = CtrlLockCursorEnum.Chevron;

	[Editable, ScriptProperty]
	public int ChatBubbleRenderDistance
	{
		get;
		set { field = value; }
	} = 40;

	[Editable, ScriptProperty, DefaultValue(6)]
	public int HotbarSize
	{
		get;
		set
		{
			CoreUI?.Inventory?.MaximumToolSlot = value;
			field = value;
			OnPropertyChanged();
		}
	} = 6;

	[Editable, ScriptProperty, ScriptLegacyProperty("UserCardEnabled")]
	public bool UseUserCard
	{
		get;
		set
		{
			field = value;
			RefreshCoreUIsVisibility();
			OnPropertyChanged();
		}
	} = true;

	[Editable, ScriptProperty, ScriptLegacyProperty("ChatEnabled")]
	public bool UseChat
	{
		get => field && ClientSettingsService.Instance?.Get<bool>(ClientSettingKeys.Chat.ChatEnabled) != false;
		set { field = value; RefreshCoreUIsVisibility(); OnPropertyChanged(); }
	} = true;

	[Editable, ScriptProperty, ScriptLegacyProperty("HealthBarEnabled")]
	public bool UseHealthBar
	{
		get;
		set
		{
			field = value;
			RefreshCoreUIsVisibility();
			OnPropertyChanged();
		}
	} = true;

	[Editable, ScriptProperty, ScriptLegacyProperty("LeaderboardEnabled")]
	public bool UseLeaderboard
	{
		get;
		set
		{
			field = value;
			RefreshCoreUIsVisibility();
			OnPropertyChanged();
		}
	} = true;

	[Editable, ScriptProperty, ScriptLegacyProperty("HotbarEnabled")]
	public bool UseHotbar
	{
		get;
		set
		{
			field = value;
			RefreshCoreUIsVisibility();
			OnPropertyChanged();
		}
	} = true;

	[Editable, ScriptProperty]
	public bool UseBackpack
	{
		get;
		set
		{
			field = value;
			RefreshCoreUIsVisibility();
			OnPropertyChanged();
		}
	} = true;

	[Editable, ScriptProperty, ScriptLegacyProperty("MenuButtonEnabled")]
	public bool UseMenuButton
	{
		get;
		set
		{
			field = value;
			RefreshCoreUIsVisibility();
			OnPropertyChanged();
		}
	} = true;

	[Editable, ScriptProperty]
	public bool UseEmoteWheel
	{
		get;
		set
		{
			field = value;
			RefreshCoreUIsVisibility();
			OnPropertyChanged();
		}
	} = true;

	[Editable, ScriptProperty]
	public bool CanRespawn
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	} = true;

	public override void Init()
	{
		if (Root != null && Root.IsLoaded)
		{
			OnGameLoaded();
		}
		else if (Root != null)
		{
			Root.Loaded.Once(OnGameLoaded);
		}

		base.Init();
	}

	private void RefreshCoreUIsVisibility()
	{
		if (CoreUI != null)
		{
			CoreUI.UserCard.Visible = UseUserCard;
			CoreUI.Chat.Visible = UseChat;
			CoreUI.ChatButton.Visible = UseChat;
			CoreUI.HealthBar.Visible = UseHealthBar;
			CoreUI.Leaderboard.Visible = UseLeaderboard;
			CoreUI.Inventory.MaximumToolSlot = HotbarSize;
			CoreUI.Inventory.Visible = UseHotbar;
			CoreUI.InventoryButton.Visible = UseBackpack;
			if (!UseBackpack)
			{
				CoreUI.Inventory.CloseBackpack();
				CoreUI.InventoryButton.SetPressedNoSignal(false);
			}
			CoreUI.MenuButton.Visible = UseMenuButton;
			CoreUI.EmoteWheel.UseEmoteWheel = UseEmoteWheel;
		}
	}

	public override void Ready()
	{
		RefreshCoreUIsVisibility();
		base.Ready();
	}

	private void OnGameLoaded()
	{
		if (Root.Network.IsServer || Root.SessionType != World.SessionTypeEnum.Client) { return; }

		CoreUIRoot coreUI = Godot.ResourceLoader.Load<Godot.PackedScene>(CoreUIPath).Instantiate<CoreUIRoot>();
		coreUI.Root = Root;
		coreUI.Service = this;
		CoreUI = coreUI;
		coreUI.Inventory.MaximumToolSlot = HotbarSize;
		GDNode.AddChild(coreUI, true, Godot.Node.InternalMode.Front);
		RefreshCoreUIsVisibility();
	}

	internal async Task<CoreUIRoot> WaitRoot()
	{
		if (CoreUI != null)
		{
			return CoreUI;
		}

		while (CoreUI == null)
		{
			await Task.Delay(100);
		}

		return CoreUI;
	}

	[ScriptEnum("CtrlLockCursor")]
	public enum CtrlLockCursorEnum
	{
		None,
		Chevron,
		Stereotypical,
		StereotypicalDot,
		Tactical,
		Dot,
		TacticalDot,
		Plus,
		X
	}
}
