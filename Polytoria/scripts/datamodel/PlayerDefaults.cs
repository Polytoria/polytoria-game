// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;

namespace Polytoria.Datamodel;

[Static("PlayerDefaults")]
public sealed partial class PlayerDefaults : HiddenBase
{
	[Editable, ScriptProperty]
	public float MaxHealth
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public float WalkSpeed
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public float SprintSpeed
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public float JumpPower
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public float MaxSlopeAngle
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public float RespawnTime
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public Color ChatColor
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	}


	[Editable, ScriptProperty]
	public bool ChatColorsEnabled
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public bool CanMove
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	}


	[Editable, ScriptProperty]
	public float StaminaBurn
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, ScriptLegacyProperty("StaminaEnabled")]
	public bool UseStamina
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	}

	[Editable(IsHidden = true)]
	public bool StaminaEnabled
	{
		get => UseStamina;
		set
		{
			UseStamina = value;
		}
	}

	[Editable, ScriptProperty, SyncVar(Unreliable = true)]
	public float Stamina
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public float MaxStamina
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public float StaminaRegen
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	}


	[Editable, ScriptProperty]
	public bool KeepInventory
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	}


	[Editable, ScriptProperty]
	public bool UseHeadTurning
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public bool UseBubbleChat
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public bool AutoLoadAppearance
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public bool LoadAppearanceTools
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public Player.PlayerMovementModeEnum MovementMode
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	}

	public Inventory? Inventory => FindChild<Inventory>("Inventory")!;

	public override void Init()
	{
		LoadDefaults();
		base.Init();
	}

	[ScriptMethod]
	public void LoadDefaults()
	{
		MaxHealth = 100f;
		WalkSpeed = 16f;
		JumpPower = 36f;
		MaxSlopeAngle = 80f;
		ChatColor = new Color(1, 1, 1);
		ChatColorsEnabled = true;
		RespawnTime = 5.0f;
		CanMove = true;
		SprintSpeed = 25f;
		Stamina = 0f;
		MaxStamina = 3f;
		UseStamina = true;
		StaminaRegen = 1.2f;
		StaminaBurn = 1.2f;
		UseHeadTurning = true;
		UseBubbleChat = true;
		AutoLoadAppearance = true;
		LoadAppearanceTools = true;
		MovementMode = Player.PlayerMovementModeEnum.Default;
	}
}
