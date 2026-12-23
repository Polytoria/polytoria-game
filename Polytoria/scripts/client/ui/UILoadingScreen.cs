// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Schemas.API;
using Polytoria.Shared.AssetLoaders;

namespace Polytoria.Client.UI;

public partial class UILoadingScreen : Control
{
	[Export] private Label _statusLabel = null!;
	[Export] private ProgressBar _statusProgressbar = null!;
	[Export] public Control? Loader { get; private set; }
	[Export] private TextureRect _gameThumbnailRect = null!;
	[Export] private TextureRect _gameIconRect = null!;
	[Export] private Label _gameTitleLabel = null!;
	[Export] private Label _gameCreatorLabel = null!;
	[Export] private Control _gameDetailsContainer = null!;
	[Export] private AnimationPlayer _animPlay = null!;
	[Export] private AnimationPlayer _bgAnimPlay = null!;

	private bool _infoReady = false;
	private bool _iconAppeared = false;
	private bool _bgAppeared = false;
	private (int Current, int Max)? _pendingProgress;

	private ClientEntry _entry = null!;

	public override void _Ready()
	{
		if (GetNodeOrNull("../../") is not ClientEntry)
		{
			Visible = false;
			SetProcess(false);
			return;
		}

		_entry = GetNode<ClientEntry>("../../");
		if (_entry.IsNetEssentialsReady)
		{
			NetworkEssentialsReady();
		}
		else
		{
			_entry.NetworkEssentialsReady += NetworkEssentialsReady;
		}

		_gameDetailsContainer.Visible = false;

		SetStatusText("Waiting for server...");
		Visible = true;
	}

	public override void _Process(double delta)
	{
		ShowPendingProgress();
		base._Process(delta);
	}

	public override void _ExitTree()
	{
		// The world info can arrive after the loading screen is gone
		_entry?.Root?.WorldInfoReady -= OnWorldInfoReady;
		_entry?.Root?.WorldMediaReady -= OnWorldMediaReady;
		base._ExitTree();
	}

	private void OnGameThumbnailLoaded(Resource resource)
	{
		if (!IsInstanceValid(this) || _bgAppeared) return;
		_bgAppeared = true;

		_gameThumbnailRect.Texture = (Texture2D)resource;
		_bgAnimPlay.Play("fade_in");
	}

	private void SetStatusText(string text)
	{
		ShowPendingProgress();
		_statusLabel.Text = text;
	}

	private void NetworkEssentialsReady()
	{
		_entry.NetworkService.ClientReady += OnClientReady;
		_entry.NetworkService.ClientWorldReady += OnWorldReady;
		_entry.NetworkService.ReplicateSync.InstanceLoadedProgress += InstanceLoadedProgress;
		_entry.NetworkService.ClientConnectedToServer += OnClientConnectedToServer;
		_entry.TargetServerReady += OnServerReady;
		_entry.NetworkEssentialsReady -= NetworkEssentialsReady;

		// Hide loading screen if is server
		if (_entry.NetworkService.IsServer)
		{
			Visible = false;
		}
		SetStatusText("Waiting for server...");

		if (_entry.Root != null)
		{
			if (_entry.Root.WorldInfo.HasValue)
			{
				OnWorldInfoReady(_entry.Root.WorldInfo.Value);
			}
			else
			{
				_entry.Root.WorldInfoReady += OnWorldInfoReady;
			}

			if (_entry.Root.WorldMedia != null)
			{
				OnWorldMediaReady(_entry.Root.WorldMedia);
			}
			else
			{
				_entry.Root.WorldMediaReady += OnWorldMediaReady;
			}
		}
	}

	private void OnWorldInfoReady(APIPlaceInfo info)
	{
		_gameIconRect.LoadImageAsset(ResourceType.PlaceIcon, (uint)info.Id);

		_gameTitleLabel.Text = info.Name;
		_gameCreatorLabel.Text = "By " + info.Creator.Name;
		AppearInfo();
	}

	private void AppearInfo()
	{
		// Late info must not replace the fade-out, which removes this screen when it ends
		if (_iconAppeared || _animPlay.CurrentAnimation == "load_ready") return;
		_iconAppeared = true;
		_animPlay.Play("info_appear");
		_gameDetailsContainer.Visible = true;
	}

	private void OnWorldMediaReady(APIPlaceMedia[] _)
	{
		uint mediaID = (uint)_entry.Root.FirstWorldMedia;
		if (mediaID == 0) return;
		AssetLoader.Singleton.GetResource(new() { Type = ResourceType.PlaceThumbnail, ID = mediaID }, OnGameThumbnailLoaded);
	}

	private void InstanceLoadedProgress(int current, int max)
	{
		Loader?.QueueFree();
		Loader = null;
		_pendingProgress = (current, max);
	}

	// Many instances load in one frame, so the progress is shown once per frame
	private void ShowPendingProgress()
	{
		if (_pendingProgress is not (int current, int max)) return;
		_pendingProgress = null;
		_statusProgressbar.MaxValue = max;
		_statusProgressbar.Value = current;
		_statusLabel.Text = $"Constructing ({current}/{max})...";
	}

	private void OnWorldReady()
	{
		SetStatusText("Waiting for player");
	}

	private void OnServerReady()
	{
		SetStatusText("Connecting...");
	}

	private void OnClientConnectedToServer()
	{
		SetStatusText("Downloading world...");
	}

	private void OnClientReady()
	{
		SetStatusText("Ready!");
		_animPlay.Play("load_ready");
		SetProcess(false);

		// A thumbnail that arrives from now on is too late to fade in
		_bgAppeared = true;
	}
}
