// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Datamodel;
using Polytoria.Shared;
using System.Collections.Generic;

namespace Polytoria.Tests;

public class PlayerMovementTest
{
	public PlayerMovementTest()
	{
		Globals.UseNodes = false;
	}

	private static List<float> RecordStamina(Player player)
	{
		List<float> values = [];
		player.PropertyChanged.Connect(name =>
		{
			if (name is nameof(Player.Stamina)) values.Add(player.Stamina);
		});
		return values;
	}

	[Fact]
	public void StaminaRegen_NeverReportsMoreThanMax()
	{
		Player player = new() { MaxStamina = 3, StaminaRegen = 1, Stamina = 2.5f };
		List<float> values = RecordStamina(player);

		for (int i = 0; i < 3; i++)
		{
			player.AddStaminaTick(0.4);
		}

		Assert.Equal(3, values.Count);
		Assert.Equal(2.9f, values[0], 0.0001f);
		Assert.Equal(3, values[1]);
		Assert.Equal(3, values[2]);
	}

	[Fact]
	public void StaminaRegen_ClampsToLoweredMax()
	{
		Player player = new() { MaxStamina = 3, StaminaRegen = 1, Stamina = 3 };
		player.MaxStamina = 1;

		player.AddStaminaTick(0.1);

		Assert.Equal(1, player.Stamina);
	}

	[Fact]
	public void StaminaBurn_NeverReportsLessThanZero()
	{
		Player player = new() { MaxStamina = 3, StaminaBurn = 1, Stamina = 0.5f };
		List<float> values = RecordStamina(player);

		for (int i = 0; i < 3; i++)
		{
			player.RemoveStaminaTick(0.4);
		}

		Assert.Equal(3, values.Count);
		Assert.Equal(0.1f, values[0], 0.0001f);
		Assert.Equal(0, values[1]);
		Assert.Equal(0, values[2]);
	}

	[Fact]
	public void StaminaTicks_DoNothingWithoutStamina()
	{
		Player player = new() { UseStamina = false, MaxStamina = 3, Stamina = 1 };

		player.AddStaminaTick(1);
		player.RemoveStaminaTick(1);

		Assert.Equal(1, player.Stamina);
	}
}
