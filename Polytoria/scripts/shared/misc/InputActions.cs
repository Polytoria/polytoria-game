// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;

namespace Polytoria.Shared.Misc;

/// <summary>
/// Input map names that are polled or matched often enough to be worth keeping as StringNames
/// </summary>
internal static class InputActions
{
	public static readonly StringName Forward = "forward";
	public static readonly StringName Backward = "backward";
	public static readonly StringName Leftward = "leftward";
	public static readonly StringName Rightward = "rightward";
	public static readonly StringName Upward = "upward";
	public static readonly StringName Downward = "downward";
	public static readonly StringName Jump = "jump";
	public static readonly StringName Sprint = "sprint";
	public static readonly StringName ToggleSprint = "toggle_sprint";

	public static readonly StringName Activate = "activate";
	public static readonly StringName Screenshot = "screenshot";
	public static readonly StringName DropTool = "drop_tool";
	public static readonly StringName ToggleFreecam = "toggle_freecam";

	public static readonly StringName CameraLeftward = "cam_leftward";
	public static readonly StringName CameraRightward = "cam_rightward";
	public static readonly StringName CameraUpward = "cam_upward";
	public static readonly StringName CameraDownward = "cam_downward";
	public static readonly StringName ZoomIn = "zoom_in";
	public static readonly StringName ZoomOut = "zoom_out";
	public static readonly StringName ToggleFirstPerson = "cam_toggle_firstperson";
	public static readonly StringName CtrlLock = "ctrllock";
	public static readonly StringName FreelookShift = "freelook_shift";
	public static readonly StringName FreelookGotoTarget = "freelook_goto_target";
	public static readonly StringName CameraSnapForward = "camera_snap_forward";
	public static readonly StringName CameraSnapBackward = "camera_snap_backward";

	public static readonly StringName Accept = "ui_accept";
	public static readonly StringName Chat = "chat";
	public static readonly StringName EquipToolCycleLeft = "equip_tool_cycle_left";
	public static readonly StringName EquipToolCycleRight = "equip_tool_cycle_right";
	public static readonly StringName HideUI = "hide_ui";
	public static readonly StringName LeftMouseButton = "lmb";
	public static readonly StringName ToggleBackpack = "toggle_backpack";
	public static readonly StringName ToggleConsole = "toggle_console";
	public static readonly StringName ToggleEmote = "toggle_emote";
	public static readonly StringName ToggleLeaderboard = "toggle_leaderboard";
	public static readonly StringName ToggleMenu = "toggle_menu";

	// Metadata of events that the touch controls create
	public static readonly StringName EmulatedMeta = "emulated";
}
