// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Datamodel;
using Polytoria.Datamodel.Services;
using Polytoria.Shared;
using System.Collections.Generic;
using System.Linq;

namespace Polytoria.Client.UI.Playerlist;

public partial class UILeaderboard : TouchScrollContainer
{
	private const int LeaderboardMaxHeight = 300;
	private const string ItemPath = "res://scenes/client/ui/playerlist/leaderboard_user_item.tscn";
	private const string TeamItemPath = "res://scenes/client/ui/playerlist/leaderboard_team_item.tscn";

	[Export] private Control _container = null!;
	[Export] private Control _layout = null!;
	[Export] private HBoxContainer _headerRow = null!;
	[Export] private UIUserCard _userCard = null!;
	[Export] private UIPlayerList _playerList = null!;
	[Export] public UILeaderboardUserOptions UserOptions = null!;
	public CoreUIRoot CoreUI = null!;

	private Datamodel.Stats Stats => CoreUI.Root.Stats;
	private Teams Teams => CoreUI.Root.Teams;
	private World World => CoreUI.Root;

	private readonly Dictionary<Player, UILeaderboardUserItem> _playerToItem = [];
	private readonly Dictionary<Team, UILeaderboardTeamItem> _teamToItem = [];
	private readonly Dictionary<Team, double> _teamTotals = [];
	private readonly HashSet<Stat> _changedStats = [];
	private UILeaderboardTeamItem? _neutralTeamItem;
	private Players _players = null!;
	private bool _queueRefresh = false;
	private bool _queueTeamUpdate = false;
	private bool _queueResort = false;

	public override void _Ready()
	{
		_players = CoreUI.Root.Players;

		_players.PlayerAdded.Connect(OnPlayerAdded);
		_players.PlayerRemoved.Connect(RemovePlayer);

		Stats.StatAdded.Connect(OnStatDefinitionChanged);
		Stats.StatPropertyChanged.Connect(OnStatDefinitionChanged);
		Stats.StatRemoved.Connect(OnStatDefinitionChanged);

		Teams.TeamAdded.Connect(TeamChanged);
		Teams.TeamRemoved.Connect(TeamChanged);

		Teams.TeamUpdateDispatch += QueueSortList;

		VisibilityChanged += () => LeaderboardUpdate();

		Refresh();
	}

	public override void _ExitTree()
	{
		_players.PlayerAdded.Disconnect(OnPlayerAdded);
		_players.PlayerRemoved.Disconnect(RemovePlayer);

		Stats.StatAdded.Disconnect(OnStatDefinitionChanged);
		Stats.StatPropertyChanged.Disconnect(OnStatDefinitionChanged);
		Stats.StatRemoved.Disconnect(OnStatDefinitionChanged);

		Teams.TeamAdded.Disconnect(TeamChanged);
		Teams.TeamRemoved.Disconnect(TeamChanged);

		Teams.TeamUpdateDispatch -= QueueSortList;

		foreach (var player in _playerToItem.Keys)
		{
			player.StatChanged.Disconnect(OnPlayerStatChanged);
			player.TeamChanged.Disconnect(OnPlayerTeamChanged);
		}

		_neutralTeamItem?.QueueFree();
		_neutralTeamItem = null;

		base._ExitTree();
	}

	public override void _Process(double delta)
	{
		// Changes are kept until the leaderboard is shown again
		if (_playerList.IsLeaderboardShown && IsVisibleInTree())
		{
			ApplyQueuedChanges();
		}
		base._Process(delta);
	}

	private void ApplyQueuedChanges()
	{
		if (_queueRefresh)
		{
			Refresh();
		}
		if (_queueTeamUpdate)
		{
			_queueTeamUpdate = false;
			_queueResort = true;
			_changedStats.UnionWith(Stats.GetVisibleStats());
			UpdateNeutralTeam();
			ApplyTeamVisibility();
			LeaderboardUpdate();
		}
		if (_changedStats.Count > 0)
		{
			UpdateTeamTotals();
		}
		if (_queueResort)
		{
			SortList();
		}
	}

	private void OnStatDefinitionChanged(Stat stat)
	{
		_queueRefresh = true;
	}

	private void TeamChanged(Team _)
	{
		_queueRefresh = true;
	}

	public void Refresh()
	{
		_queueRefresh = false;
		_queueTeamUpdate = false;
		CreateHeader();

		foreach (var player in _playerToItem.Keys)
		{
			player.StatChanged.Disconnect(OnPlayerStatChanged);
			player.TeamChanged.Disconnect(OnPlayerTeamChanged);
		}

		var savedTeamCollapse = new Dictionary<Team, bool>();
		foreach (var kvp in _teamToItem)
		{
			savedTeamCollapse[kvp.Key] = kvp.Value.IsCollapsed;
		}
		bool savedNeutralCollapse = _neutralTeamItem?.IsCollapsed ?? false;

		foreach (var item in _playerToItem)
		{
			item.Value.QueueFree();
		}
		foreach (var item in _teamToItem)
		{
			item.Value.QueueFree();
		}
		_neutralTeamItem?.QueueFree();
		_playerToItem.Clear();
		_teamToItem.Clear();
		_neutralTeamItem = null;

		foreach (Player plr in _players.GetPlayers())
		{
			AddPlayer(plr);
		}

		if (_players.LocalPlayer != null && !_playerToItem.ContainsKey(_players.LocalPlayer))
		{
			AddPlayer(_players.LocalPlayer);
		}

		foreach (Team team in Teams.GetTeams())
		{
			AddTeam(team);
		}

		UpdateNeutralTeam();

		_changedStats.Clear();
		_changedStats.UnionWith(Stats.GetVisibleStats());
		UpdateTeamTotals();
		SortList();

		foreach (var kvp in _teamToItem)
		{
			if (savedTeamCollapse.TryGetValue(kvp.Key, out bool collapsed) && collapsed)
			{
				kvp.Value.SetCollapsed(true);
			}
		}
		if (savedNeutralCollapse && _neutralTeamItem != null)
		{
			_neutralTeamItem.SetCollapsed(true);
		}

		ApplyTeamVisibility();
		LeaderboardUpdate();
	}

	private void OnPlayerAdded(Player player)
	{
		AddPlayer(player);
		_queueTeamUpdate = true;
		ApplyTeamVisibility();
		LeaderboardUpdate();
	}

	private void AddPlayer(Player player)
	{
		if (_playerToItem.ContainsKey(player))
			return;

		UILeaderboardUserItem card = Globals.CreateInstanceFromScene<UILeaderboardUserItem>(ItemPath);
		card.TargetPlayer = player;
		card.Leaderboard = this;

		_layout.AddChild(card);

		foreach (var st in Stats.GetVisibleStats())
			card.AddStat(st);

		player.StatChanged.Connect(OnPlayerStatChanged);
		player.TeamChanged.Connect(OnPlayerTeamChanged);
		_playerToItem[player] = card;
	}

	private void AddTeam(Team team)
	{
		UILeaderboardTeamItem card = Globals.CreateInstanceFromScene<UILeaderboardTeamItem>(TeamItemPath);
		card.TargetTeam = team;
		card.Leaderboard = this;

		_layout.AddChild(card);

		foreach (var st in Stats.GetVisibleStats())
		{
			card.AddStat(st);
		}

		_teamToItem[team] = card;
	}

	private void RemovePlayer(Player player)
	{
		if (!_playerToItem.TryGetValue(player, out UILeaderboardUserItem? card))
			return;

		player.StatChanged.Disconnect(OnPlayerStatChanged);
		player.TeamChanged.Disconnect(OnPlayerTeamChanged);
		card.QueueFree();
		_playerToItem.Remove(player);

		if (UserOptions.Target == player)
		{
			UserOptions.Disappear();
		}

		_queueTeamUpdate = true;
	}

	internal UILeaderboardUserItem? GetUserItem(Player player)
	{
		return _playerToItem.GetValueOrDefault(player);
	}

	/// <summary>
	/// Get the team whose section the player belongs to. A player can still refer to a team that was removed.
	/// </summary>
	private Team? GetShownTeam(Player player)
	{
		return player.Team != null && _teamToItem.ContainsKey(player.Team) ? player.Team : null;
	}

	/// <summary>
	/// Write the total of every team to <see cref="_teamTotals"/>
	/// </summary>
	private void SumTeamTotals(Stat stat, Player[] players)
	{
		_teamTotals.Clear();
		foreach (Player player in players)
		{
			if (player.Team != null && stat.Get(player) is double value)
			{
				_teamTotals[player.Team] = _teamTotals.GetValueOrDefault(player.Team) + value;
			}
		}
	}

	private void UpdateTeamTotals()
	{
		if (_teamToItem.Count > 0)
		{
			Player[] players = _players.GetPlayers();
			foreach (Stat stat in _changedStats)
			{
				SumTeamTotals(stat, players);
				foreach ((Team team, UILeaderboardTeamItem item) in _teamToItem)
				{
					item.SetTotal(stat, _teamTotals.GetValueOrDefault(team));
				}
				_neutralTeamItem?.SetTotal(stat, GetNeutralStatTotal(stat));
			}
		}
		_changedStats.Clear();
	}

	public void SortList()
	{
		_queueResort = false;
		Stat? stat = Stats.FindChildByIndex(0) as Stat;
		if (stat != null && _teamToItem.Count > 0)
		{
			SumTeamTotals(stat, _players.GetPlayers());
		}

		var allItems = new List<(int TeamIndex, double? Value, int ItemType, Node Item)>();

		foreach (var kvp in _teamToItem)
		{
			var teamIndex = kvp.Key.Index;
			double? value = stat != null ? _teamTotals.GetValueOrDefault(kvp.Key) : null;
			allItems.Add((teamIndex, value, 0, kvp.Value));
		}

		foreach (var kvp in _playerToItem)
		{
			var teamIndex = GetShownTeam(kvp.Key)?.Index ?? int.MaxValue;
			var value = stat?.Get(kvp.Key) as double?;
			allItems.Add((teamIndex, value, 1, kvp.Value));
		}

		if (_neutralTeamItem != null)
		{
			allItems.Add((int.MaxValue, null, 0, _neutralTeamItem));
		}

		var sortedItems = allItems.OrderBy(x => x.TeamIndex).ThenBy(x => x.ItemType);

		if (stat != null)
		{
			sortedItems = sortedItems
				.ThenByDescending(x => x.Value.HasValue)
				.ThenByDescending(x => x.Value ?? double.MinValue);
		}

		var itemsList = sortedItems.ToList();

		for (int i = 0; i < itemsList.Count; i++)
		{
			// The header is always the first child
			if (itemsList[i].Item.GetIndex() != i + 1)
			{
				_layout.MoveChild(itemsList[i].Item, i + 1);
			}
		}
	}

	public void QueueSortList()
	{
		_queueResort = true;
	}

	private void ApplyTeamVisibility()
	{
		foreach (var kvp in _playerToItem)
		{
			UILeaderboardTeamItem? teamItem = GetShownTeam(kvp.Key) is Team team ? _teamToItem[team] : _neutralTeamItem;
			kvp.Value.Visible = teamItem?.IsCollapsed != true;
		}
	}

	public void OnTeamCollapseToggled(UILeaderboardTeamItem teamItem)
	{
		ApplyTeamVisibility();
		LeaderboardUpdate();
	}

	/// <summary>
	/// Show the neutral team only while there are both teams and players without one
	/// </summary>
	private void UpdateNeutralTeam()
	{
		bool isNeeded = _teamToItem.Count > 0 && _playerToItem.Keys.Any(p => GetShownTeam(p) == null);
		if (isNeeded == (_neutralTeamItem != null))
			return;

		if (!isNeeded)
		{
			_neutralTeamItem?.QueueFree();
			_neutralTeamItem = null;
			return;
		}

		UILeaderboardTeamItem card = Globals.CreateInstanceFromScene<UILeaderboardTeamItem>(TeamItemPath);
		card.Leaderboard = this;
		card.SetNeutral("Neutral Team", new Color(0.56f, 0.61f, 0.66f));
		_layout.AddChild(card);
		_neutralTeamItem = card;
		foreach (var st in Stats.GetVisibleStats())
			card.AddStat(st);
	}

	private double GetNeutralStatTotal(Stat stat)
	{
		double total = 0;
		foreach (var kvp in _playerToItem)
		{
			if (GetShownTeam(kvp.Key) == null && stat.Get(kvp.Key) is double d)
				total += d;
		}
		return total;
	}

	private void OnPlayerTeamChanged(Team? team)
	{
		_queueTeamUpdate = true;
	}

	private void OnPlayerStatChanged(Stat stat, object? _)
	{
		if (stat.Visible)
		{
			_changedStats.Add(stat);
		}
	}

	private void CreateHeader()
	{
		var statsBox = _headerRow.FindChild("Stats") as HBoxContainer;
		if (statsBox == null)
			return;

		foreach (Node node in statsBox.GetChildren())
		{
			node.QueueFree();
		}

		foreach (var stat in Stats.GetVisibleStats())
		{
			if (stat.IsDeleted) continue;
			Label headerLabel = new()
			{
				Text = FilterService.Filter(stat.GetDisplayName()),
				CustomMinimumSize = new(70, 0),
				HorizontalAlignment = HorizontalAlignment.Center,
				TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
			};
			headerLabel.AddThemeFontSizeOverride("font_size", 13);
			statsBox.AddChild(headerLabel);
		}
	}

	private float GetMaxHeight()
	{
		if (!Globals.IsMobileBuild)
		{
			return LeaderboardMaxHeight;
		}

		float viewportHeight = GetViewportRect().Size.Y;
		const float reservedBottom = 240f;
		return Mathf.Clamp(viewportHeight - reservedBottom - GlobalPosition.Y, 120f, LeaderboardMaxHeight);
	}

	private async void LeaderboardUpdate()
	{
		_container.Visible = Visible && _playerToItem.Count > 0;

		if (!Visible || _playerToItem.Count == 0)
			return;

		// Resize based on container, need to be resized on next frame
		await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
		float ys = _layout.Size.Y + 16;

		if (ys > GetMaxHeight())
		{
			ys = GetMaxHeight();
		}

		_container.Size = new(_userCard.Size.X, ys);
		await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
		_container.SetAnchorsAndOffsetsPreset(LayoutPreset.TopRight, LayoutPresetMode.KeepSize);
	}
}
