// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Datamodel;

namespace Polytoria.Client.UI.Playerlist;

public partial class UILeaderboardUserOptions : Control
{
	[Export] private AnimationPlayer _animPlay = null!;
	[Export] private Control _optionsLayout = null!;
	[Export] private Button _addFriendBtn = null!;
	[Export] private Button _removeFriendBtn = null!;
	[Export] private Button _viewProfileBtn = null!;
	[Export] private Button _muteBtn = null!;
	[Export] private Control _loaderView = null!;
	public bool Active { get; private set; } = false;
	public Player? Target;
	private UILeaderboard _leaderboard = null!;
	private World _root = null!;
	private int _lastReq = 0;

	public override void _Ready()
	{
		Visible = false;
		_viewProfileBtn.Pressed += OnViewProfile;
		_addFriendBtn.Pressed += OnAddFriend;
		_removeFriendBtn.Pressed += OnRemoveFriend;
		_muteBtn.Pressed += OnMute;
		base._Ready();
	}

	private void OnMute()
	{
		if (Target == null) return;
		Target.IsMuted = !Target.IsMuted;
		Disappear();
	}

	private void OnAddFriend()
	{
		if (Target == null) return;
		_root.Social.LocalSendFriendshipRequest(Target, Datamodel.Services.SocialService.FriendshipRequestType.Friend);
		Disappear();
	}

	private void OnRemoveFriend()
	{
		if (Target == null) return;
		_root.Social.LocalSendFriendshipRequest(Target, Datamodel.Services.SocialService.FriendshipRequestType.Unfriend);
		Disappear();
	}

	private void OnViewProfile()
	{
		if (Target == null) return;

		// Open profile on Polytoria
		OS.ShellOpen($"https://polytoria.com/u/{Target.Name}");

		Disappear();
	}

	private void ShowLoader(bool show)
	{
		_loaderView.Visible = show;
		_optionsLayout.Visible = !show;
	}

	public async void PopupAt(UILeaderboardUserItem item)
	{
		if (Active) return;
		_lastReq++;
		Active = true;
		Target = item.TargetPlayer;
		_leaderboard = item.Leaderboard;
		_root = _leaderboard.CoreUI.Root;

		_muteBtn.Visible = !item.TargetPlayer.IsLocal;
		_muteBtn.Text = item.TargetPlayer.IsMuted ? "Unmute" : "Mute";

		GlobalPosition = item.GetNode<Control>("InfoSpawn").GlobalPosition;
		_animPlay.Stop();
		_animPlay.Play("appear");

		// TODO: Do add/remove friend options
		/*
		int myReq = _lastReq;
		
		ShowLoader(true);

		// Fetch friendship status
		bool isFriends = await _root.Social.WebCheckAreFriends(_root.Players.LocalPlayer.UserID, item.TargetPlayer.UserID);

		// If another option opened
		if (myReq != _lastReq) return;
		_addFriendBtn.Visible = !isFriends;
		_removeFriendBtn.Visible = isFriends;
		ShowLoader(false);
		*/
	}

	public void Disappear()
	{
		if (!Active) return;
		Active = false;
		Target = null;
		_animPlay.Stop();
		_animPlay.Play("disappear");
	}

	public override void _Input(InputEvent @event)
	{
		if (@event is InputEventMouseButton btn && btn.IsReleased())
		{
			if (!_optionsLayout.GetGlobalRect().HasPoint(btn.GlobalPosition))
			{
				// The row is looked up each time, because a refresh replaces all rows
				if (Target != null && _leaderboard.GetUserItem(Target)?.GetGlobalRect().HasPoint(btn.GlobalPosition) == true)
				{
					return; // Click was on the target item, ignore
				}

				Disappear();
			}
		}
		base._Input(@event);
	}
}
