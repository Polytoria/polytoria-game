// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Attributes;
using Polytoria.Scripting;

namespace Polytoria.Datamodel;

[Instantiable]
public partial class Seat : Part
{
	[SyncVar, ScriptProperty]
	public NPC? Occupant
	{
		get
		{
			if (field != null && field.IsDeleted)
			{
				field = null;
			}

			return field;
		}
		set;
	} = null;

	[Editable, ScriptProperty, DefaultValue(true)]
	public bool CanPlayerSit
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue(false)]
	public bool CanNPCSit
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue(true)]
	public bool SitDirectionLocked
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	}

	[ScriptProperty] public PTSignal<NPC> Sat { get; private set; } = new();
	[ScriptProperty] public PTSignal<NPC> Vacated { get; private set; } = new();

	public override void Init()
	{
		base.Init();
		if (Root.Network.IsServer)
		{
			Touched.Connect(OnSeatTouched);
			Destroying.Connect(OnSeatDestroying);
		}
		else
		{
			TransformChanged += OnSeatMoved;
		}
	}

	public override void PreDelete()
	{
		TransformChanged -= OnSeatMoved;
		base.PreDelete();
	}

	private void OnSeatMoved()
	{
		Occupant?.FollowSeat();
	}

	private void OnSeatDestroying()
	{
		Occupant?.Unsit(false);
	}

	internal void InvokeSat(NPC npc)
	{
		Sat.Invoke(npc);
	}

	internal void InvokeVacated(NPC npc)
	{
		Vacated.Invoke(npc);
	}

	private void OnSeatTouched(Physical hit)
	{
		if (Occupant != null)
		{
			return;
		}
		if (hit is Player plr)
		{
			if (!CanPlayerSit) { return; }
			if (plr.IsSitting) { return; }
			plr.Sit(this);
		}
		else if (hit is NPC npc)
		{
			if (!CanNPCSit) { return; }
			if (npc.IsSitting) { return; }
			npc.Sit(this);
		}
	}
}
