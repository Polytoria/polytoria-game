// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using System.Collections.Generic;

namespace Polytoria.Datamodel;

[Instantiable]
public partial class Team : Instance
{
	[Editable, ScriptProperty, DefaultValue("")]
	public string DisplayName
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	} = "";

	[Editable, ScriptProperty]
	public Color Color
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
		}
	} = new(1, 0, 0);

	[ScriptMethod]
	public string GetDisplayName()
	{
		return DisplayName == string.Empty ? Name : DisplayName;
	}

	[ScriptMethod]
	public Player[] GetPlayers()
	{
		List<Player> plr = [];
		foreach (var item in Root.Players.GetPlayers())
		{
			if (item.Team == this)
			{
				plr.Add(item);
			}
		}
		return [.. plr];
	}
}
