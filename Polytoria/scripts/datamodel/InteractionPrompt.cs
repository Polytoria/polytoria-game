// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Generic;
using System.Linq;
using Godot;
using Polytoria.Attributes;
using Polytoria.Client.UI.Prompt;
using Polytoria.Datamodel.Services;
using Polytoria.Enums;
using Polytoria.Networking;
using Polytoria.Scripting;
using Polytoria.Shared;


namespace Polytoria.Datamodel;

[Instantiable]
public sealed partial class InteractionPrompt : Dynamic
{
	private const string ClassicScenePath = "res://scenes/client/ui/prompt/prompt_classic.tscn";
	private const string Style1ScenePath = "res://scenes/client/ui/prompt/prompt_style1.tscn";
	private const string Style2ScenePath = "res://scenes/client/ui/prompt/prompt_style2.tscn";

	private static readonly List<InteractionPrompt> _shownPrompts = [];
	private static readonly Dictionary<KeyCodeEnum, InteractionPrompt> _shownPerKey = [];

	private Physical? _parent;

	private bool _hiddenByServer;

	private float _farCheckTimer;

	private Node3D _prompt = null!;

	private UIInteractionPrompt? _ui;
	private UIInteractionPrompt? _hiddenUI;
	private bool _isPreview;

	private bool _inSight = true;
	private float _losTimer;
	private bool _isMouseOverParent;
	private float _timeSpentActivating;

	private bool _registered;
	private bool _shown;
	private bool _triggered;
	private bool _holding;
	private bool _inputHeld;
	private InputService.InputTypeEnum? _shownInputType;

	private readonly HashSet<Player> _hiddenFor = [];
	private readonly HashSet<Player> _shownFor = [];
	private readonly Dictionary<Player, PromptState> _states = [];

	[Editable, ScriptProperty]
	public UIModeEnum UIMode
	{
		get;
		set
		{
			field = value;
			UpdatePreview();
			OnPropertyChanged();
		}
	} = UIModeEnum.Default;

	[Editable, ScriptProperty, DefaultValue(PromptStyleEnum.Classic)]
	public PromptStyleEnum Style
	{
		get;
		set
		{
			field = value;
			HideUI();
			_hiddenUI = null;
			UpdatePreview();
			OnPropertyChanged();
		}
	} = PromptStyleEnum.Classic;

	[Editable, ScriptProperty, DefaultValue(PromptExclusivityEnum.OnePerButton)]
	public PromptExclusivityEnum Exclusivity
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	} = PromptExclusivityEnum.OnePerButton;

	[Editable(CustomPropertyControl = "KeyCode"), ScriptProperty, DefaultValue(KeyCodeEnum.E)]
	public KeyCodeEnum KeyCode
	{
		get;
		set
		{
			field = value;
			_shownInputType = null;
			UpdatePreview();
			OnPropertyChanged();
		}
	} = KeyCodeEnum.E;

	[Editable(CustomPropertyControl = "GamepadKeyCode"), ScriptProperty, DefaultValue(KeyCodeEnum.GamepadX)]
	public KeyCodeEnum GamepadKeyCode
	{
		get;
		set
		{
			field = value;
			_shownInputType = null;
			OnPropertyChanged();
		}
	} = KeyCodeEnum.GamepadX;


	[Editable, ScriptProperty, DefaultValue(true)]
	public bool Enabled
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	} = true;

	[Editable, ScriptProperty]
	public bool HideByDefault
	{
		get;
		set
		{
			field = value;
			_hiddenByServer = field;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue("Interact")]
	public string Title
	{
		get;
		set
		{
			field = value;
			RefreshText();
			OnPropertyChanged();
		}
	} = "Interact";


	[Editable, ScriptProperty, DefaultValue("[color=#a3a3a3]Subtitle[/color]")]
	public string Subtitle
	{
		get;
		set
		{
			field = value;
			RefreshText();
			OnPropertyChanged();
		}
	} = "[color=#a3a3a3]Subtitle[/color]";

	[Editable, ScriptProperty, DefaultValue(1f)]
	public float Scale
	{
		get;
		set
		{
			field = value;
			UpdatePreview();
			OnPropertyChanged();
		}
	} = 1f;

	[Editable, ScriptProperty]
	public Vector2 UIOffset
	{
		get;
		set
		{
			field = value;
			UpdatePreview();
			OnPropertyChanged();
		}
	} = Vector2.Zero;

	[Editable, ScriptProperty, DefaultValue(10.0f)]
	public float MaxDistance
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	} = 10.0f;

	[Editable, ScriptProperty, DefaultValue(0.5f)]
	public float LineOfSightThreshold
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	} = 0.5f;

	[Editable, ScriptProperty, DefaultValue(0.5f)]
	public float ActivationTime
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	} = 0.5f;

	[Editable, ScriptProperty, DefaultValue(false)]
	public bool UseParentForVisibility
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	} = false;


	[Editable, ScriptProperty, DefaultValue(true)]
	public bool RequireFacing
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	} = true;

	[Editable, ScriptProperty, DefaultValue(false)]
	public bool RequiresLineOfSight
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	} = false;

	[Editable, ScriptProperty, DefaultValue(true)]
	public bool Clickable
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	} = true;


	[ScriptProperty]
	public Player[] HiddenFor
	{
		get => _hiddenFor.ToArray();
		set
		{
			foreach (Player plr in _hiddenFor.Except(value).ToArray())
			{
				ShowFor(plr);
			}
			foreach (Player plr in value.Except(_hiddenFor).ToArray())
			{
				HideFor(plr);
			}
			OnPropertyChanged();
		}
	}

	[ScriptProperty, NoSync]
	public float Progress { get; private set; }

	private bool CanShow { get; set; }
	private bool CanActivate { get; set; }
	private float Priority { get; set; }
	internal Node3D PromptNode => _prompt;

	private KeyCodeEnum GetKey(InputService.InputTypeEnum inputType)
	{
		if (inputType == InputService.InputTypeEnum.Gamepad && GamepadKeyCode != KeyCodeEnum.None)
		{
			return GamepadKeyCode;
		}
		return KeyCode;
	}


	public void OnMouseEnterParent()
	{
		_isMouseOverParent = true;
	}

	public void OnMouseExitParent()
	{
		_isMouseOverParent = false;
	}

	public override void EnterTree()
	{
		if (Parent is Physical phy)
		{
			_parent = phy;
			phy.MouseEnter.Connect(OnMouseEnterParent);
			phy.MouseExit.Connect(OnMouseExitParent);
		}
		Root.Players?.PlayerRemoved.Connect(OnPlayerRemoved);
		Register();
		base.EnterTree();
		UpdatePreview();
	}

	public override void ExitTree()
	{
		_parent?.MouseEnter.Disconnect(OnMouseEnterParent);
		_parent?.MouseExit.Disconnect(OnMouseExitParent);
		_parent = null;
		Root?.Players?.PlayerRemoved.Disconnect(OnPlayerRemoved);
		if (_registered)
		{
			Root?.Input?.Prompts.Remove(this);
			_registered = false;
		}
		HideUI();
		SetShown(false);
		base.ExitTree();
	}

	public override Node CreateGDNode()
	{
		_prompt = new Node3D();
		return _prompt;
	}

	public override void Init()
	{
		base.Init();
		if (Root.SessionType == World.SessionTypeEnum.Creator)
		{
			_isPreview = true;
			ChildAdded.Connect(OnChildrenChanged);
			ChildRemoved.Connect(OnChildrenChanged);
			UpdatePreview();
		}
		else
		{
			_prompt.Visible = false;
		}
	}

	private void Register()
	{
		if (_registered || Root?.Input == null) return;
		Root.Input.Prompts.Add(this);
		_registered = true;
	}

	internal static void UpdatePrompts(InputService input, double delta)
	{
		_shownPrompts.Clear();
		_shownPerKey.Clear();

		World root = input.Root;
		Player? player = root.Players.LocalPlayer;
		Camera? camera = root.Environment.CurrentCamera;

		InteractionPrompt? best = null;

		Vector3? playerPosition = player?.GetGlobalPosition();
		Transform3D? cameraTransform = camera?.GetGlobalTransform();

		foreach (InteractionPrompt prompt in input.Prompts)
		{
			prompt.UpdateState(player, playerPosition, cameraTransform, delta);
			if (!prompt.CanShow) continue;

			if (prompt.Exclusivity == PromptExclusivityEnum.AlwaysShow)
			{
				_shownPrompts.Add(prompt);
				continue;
			}

			if (best == null || prompt.Beats(best))
			{
				best = prompt;
			}

			if (prompt.Exclusivity == PromptExclusivityEnum.OnePerButton)
			{
				KeyCodeEnum key = prompt.GetKey(input.LastInputType);
				if (!_shownPerKey.TryGetValue(key, out InteractionPrompt? other) || prompt.Beats(other))
				{
					_shownPerKey[key] = prompt;
				}
			}
		}

		if (best?.Exclusivity == PromptExclusivityEnum.OneGlobally)
		{
			_shownPrompts.Add(best);
		}
		else
		{
			_shownPrompts.AddRange(_shownPerKey.Values);
		}

		if (_shownPrompts.Count > 16)
		{
			_shownPrompts.Sort((a, b) => b.Priority.CompareTo(a.Priority));
			_shownPrompts.RemoveRange(16, _shownPrompts.Count - 16);
		}

		input.PromptKeys.Clear();
		foreach (InteractionPrompt prompt in _shownPrompts)
		{
			if (!prompt.CanActivate) continue;

			input.PromptKeys.Add(prompt.KeyCode);
			input.PromptKeys.Add(prompt.GamepadKeyCode);
		}

		foreach (var prompt in input.Prompts)
		{
			prompt.Tick(delta, input, _shownPrompts.Contains(prompt));
		}
	}

	private bool Beats(InteractionPrompt other)
	{
		return (CanActivate, Priority).CompareTo((other.CanActivate, other.Priority)) > 0;
	}

	private void UpdateState(Player? player, Vector3? playerPosition, Transform3D? camera, double delta)
	{
		_farCheckTimer -= (float)delta;
		if (IsHidden || _farCheckTimer > 0f)
		{
			CanShow = false;
			CanActivate = false;
			return;
		}

		Vector3 position = _prompt.GlobalPosition;
		float distance = playerPosition is Vector3 playerPos ? playerPos.DistanceTo(position) : float.PositiveInfinity;
		bool inRange = distance <= MaxDistance;

		if (distance > MaxDistance + 20f)
		{
			_farCheckTimer = 0.25f;
			CanShow = false;
			CanActivate = false;
			return;
		}

		float facing = 0f;
		if (camera is { } cameraTransform)
		{
			facing = (-cameraTransform.Basis.Z).Dot((position - cameraTransform.Origin).Normalized());

			_losTimer -= (float)delta;
			if (RequiresLineOfSight && inRange && _losTimer <= 0f)
			{
				_losTimer = 0.2f;
				Instance[] ignore = Parent is Dynamic parent ? [parent, player!] : [player!];
				_inSight = Root.Environment.HasLineOfSight(cameraTransform.Origin, position, ignore);
			}
		}

		CanShow = inRange && Enabled && !_hiddenByServer && !IsHidden
			&& (!RequiresLineOfSight || _inSight)
			&& (!UseParentForVisibility || _isMouseOverParent);
		CanActivate = CanShow && (!RequireFacing || (camera != null && facing >= LineOfSightThreshold));
		Priority = facing - distance / Mathf.Max(MaxDistance, 0.01f) * 0.25f;
	}

	private void Tick(double delta, InputService input, bool shown)
	{
		SetShown(shown);

		if (_shown && UIMode == UIModeEnum.Default)
		{
			ShowUI();
		}
		else
		{
			HideUI();
		}

		if (_ui != null && _shownInputType != input.LastInputType)
		{
			_shownInputType = input.LastInputType;
			_ui.SetKey(GetKey(input.LastInputType), input.LastInputType == InputService.InputTypeEnum.Touch);
		}

		bool active = _shown && CanActivate && input.IsGameFocused;
		bool keyDown = input.IsKeyPressed(KeyCode) || input.IsKeyPressed(GamepadKeyCode);
		bool down = keyDown || _inputHeld || (_ui?.PointerDown ?? false);
		if (!down && _triggered)
		{
			_triggered = false;
			SendPromptEvent(PromptEventEnum.TriggerEnded);
		}
		bool holding = down && !_triggered && (active || _holding && _shown && input.IsGameFocused);
		UpdateHold(holding, delta);

		if (_ui != null)
		{
			_ui.Progress = Progress;
			_ui.Focused = active || holding;
			_ui.Holding = holding || _triggered;
			_ui.PromptScale = Scale;
			_ui.ScreenOffset = UIOffset;
		}
	}

	private void SetShown(bool shown)
	{
		if (_shown == shown) return;

		_shown = shown;
		if (GodotObject.IsInstanceValid(_prompt))
		{
			_prompt.Visible = shown;
		}
		if (shown)
		{
			PromptShown.Invoke();
		}
		else
		{
			PromptHidden.Invoke();
		}
	}

	private void UpdateHold(bool holding, double delta)
	{
		if (holding != _holding)
		{
			_holding = holding;
			if (ActivationTime > 0f)
			{
				SendPromptEvent(holding ? PromptEventEnum.HoldBegan : PromptEventEnum.HoldEnded);
			}
		}

		if (holding)
		{
			_timeSpentActivating += (float)delta;

			if (_timeSpentActivating >= ActivationTime)
			{
				_triggered = true;
				SendPromptEvent(PromptEventEnum.Triggered);
			}
		}
		else if (!_triggered)
		{
			_timeSpentActivating = 0.0f;
		}

		Progress = ActivationTime > 0f ? Mathf.Clamp(_timeSpentActivating / ActivationTime, 0f, 1f) : 0f;
	}

	private void ShowUI()
	{
		if (_ui != null) return;

		if (_hiddenUI != null && GodotObject.IsInstanceValid(_hiddenUI) && !_hiddenUI.IsQueuedForDeletion())
		{
			_ui = _hiddenUI;
		}
		else
		{
			Control? layer = Root.PlayerGUI?.PromptLayer;
			if (layer == null) return;

			_ui = CreateUI();
			layer.AddChild(_ui);
		}
		_hiddenUI = null;
		_ui.Attach(this);
		RefreshText();
		_shownInputType = null;
	}

	private void HideUI()
	{
		_ui?.Detach();
		_hiddenUI = _ui ?? _hiddenUI;
		_ui = null;
	}

	private void OnChildrenChanged(Instance child)
	{
		UpdatePreview();
	}

	private void UpdatePreview()
	{
		if (!_isPreview) return;

		if (IsHidden || UIMode == UIModeEnum.GUI3D && GetChildren().Any(child => child is GUI3D))
		{
			HideUI();
			return;
		}

#if CREATOR
		if (_ui == null && Root.Container != null)
		{
			_ui = CreateUI();
			Root.Container.Overlay.AddChild(_ui);
			Root.Container.Overlay.MoveChild(_ui, 0);
			_ui.Attach(this);
			_ui.ShowAsPreview();
		}
#endif
		if (_ui == null) return;

		_ui.SetKey(KeyCode, false);
		_ui.PromptScale = Scale;
		_ui.ScreenOffset = UIOffset;
		RefreshText();
	}

	private void RefreshText()
	{
		_ui?.SetText(Title, Subtitle);
	}

	private UIInteractionPrompt CreateUI()
	{
		string scenePath = Style switch
		{
			PromptStyleEnum.Style1 => Style1ScenePath,
			PromptStyleEnum.Style2 => Style2ScenePath,
			_ => ClassicScenePath
		};
		return Globals.CreateInstanceFromScene<UIInteractionPrompt>(scenePath);
	}

	private void OnPlayerRemoved(Player plr)
	{
		_states.Remove(plr);
		_hiddenFor.Remove(plr);
		_shownFor.Remove(plr);
	}

	[ScriptMethod]
	public void HideFor(Player plr)
	{
		if (!Root.Network.IsServer) return;
		_hiddenFor.Add(plr);
		_shownFor.Remove(plr);
		RpcId(plr.PeerID, nameof(HideRPC));
	}

	[ScriptMethod]
	public void ShowFor(Player plr)
	{
		if (!Root.Network.IsServer) return;
		_hiddenFor.Remove(plr);
		_shownFor.Add(plr);
		RpcId(plr.PeerID, nameof(ShowRPC));
	}

	[ScriptMethod]
	public void InputHoldBegin()
	{
		_inputHeld = true;
	}

	[ScriptMethod]
	public void InputHoldEnd()
	{
		_inputHeld = false;
	}


	[NetRpc(AuthorityMode.Authority, TransferMode = TransferMode.Reliable)]
	private void HideRPC()
	{
		_hiddenByServer = true;
	}

	[NetRpc(AuthorityMode.Authority, TransferMode = TransferMode.Reliable)]
	private void ShowRPC()
	{
		_hiddenByServer = false;
	}

	private void SendPromptEvent(PromptEventEnum kind)
	{
		InvokePromptEvent(kind, Root.Players.LocalPlayer);
		RpcId(1, nameof(TriggerPromptEvent), (int)kind);
	}

	private void InvokePromptEvent(PromptEventEnum kind, Player? player)
	{
		PTSignal<Player>? signal = kind switch
		{
			PromptEventEnum.Triggered => Interacted,
			PromptEventEnum.TriggerEnded => TriggerEnded,
			PromptEventEnum.HoldBegan => HoldBegan,
			PromptEventEnum.HoldEnded => HoldEnded,
			_ => null
		};
		signal?.Invoke(player);
	}

	[NetRpc(AuthorityMode.Any, TransferMode = TransferMode.Reliable)]
	private void TriggerPromptEvent(int kind)
	{
		Player? p = Root.Players.GetPlayerFromPeerID(RemoteSenderId);
		if (p == null)
		{
			return;
		}
		if (!_states.TryGetValue(p, out PromptState? state))
		{
			state = new();
			_states[p] = state;
		}

		bool canStart = Enabled && !_hiddenFor.Contains(p) && (!HideByDefault || _shownFor.Contains(p)) && p.GetGlobalPosition().DistanceTo(GetGlobalPosition()) <= MaxDistance + 10f;

		switch ((PromptEventEnum)kind)
		{
			case PromptEventEnum.HoldBegan:
				if (!canStart || state.Holding || state.Triggered) return;
				state.Holding = true;
				break;
			case PromptEventEnum.HoldEnded:
				if (!state.Holding) return;
				state.Holding = false;
				break;
			case PromptEventEnum.Triggered:
				if (!canStart || state.Triggered || ActivationTime > 0f && !state.Holding) return;
				state.Triggered = true;
				break;
			case PromptEventEnum.TriggerEnded:
				if (!state.Triggered) return;
				state.Triggered = false;
				break;
			default:
				return;
		}
		InvokePromptEvent((PromptEventEnum)kind, p);
	}

	[ScriptProperty] public PTSignal<Player> Interacted { get; } = new();
	[ScriptProperty] public PTSignal<Player> TriggerEnded { get; } = new();
	[ScriptProperty] public PTSignal<Player> HoldBegan { get; } = new();
	[ScriptProperty] public PTSignal<Player> HoldEnded { get; } = new();
	[ScriptProperty] public PTSignal PromptShown { get; } = new();
	[ScriptProperty] public PTSignal PromptHidden { get; } = new();

	[ScriptEnum("UIMode")]
	public enum UIModeEnum
	{
		Default,
		GUI3D
	}

	[ScriptEnum("PromptStyle")]
	public enum PromptStyleEnum
	{
		Classic,
		Style1,
		Style2
	}

	[ScriptEnum("PromptExclusivity")]
	public enum PromptExclusivityEnum
	{
		OnePerButton,
		OneGlobally,
		AlwaysShow
	}

	private enum PromptEventEnum
	{
		Triggered,
		TriggerEnded,
		HoldBegan,
		HoldEnded
	}

	private sealed class PromptState
	{
		public bool Holding;
		public bool Triggered;
	}
}
