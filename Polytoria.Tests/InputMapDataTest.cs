// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Datamodel.Data;
using Polytoria.Enums;

namespace Polytoria.Tests;

public class InputMapDataTest
{
	[Fact]
	public void SaveToString_RoundTrips()
	{
		InputMapData map = new();
		map.BindButton("Fire").Buttons.AddButton(InputButton.New(KeyCodeEnum.MouseLeft));
		map.BindVector2("Move").Up.AddButton(InputButton.New(KeyCodeEnum.W));
		map.BindAxis("Zoom");

		string saved = map.SaveToString();
		InputMapData loaded = InputMapData.LoadFromString(saved);

		Assert.Equal(saved, loaded.SaveToString());
		InputActionButton fire = Assert.IsType<InputActionButton>(loaded.FindAction("Fire"));
		Assert.Equal([InputButton.New(KeyCodeEnum.MouseLeft)], fire.Buttons.GetButtons());
	}

	[Fact]
	public void FindAction_ReturnsTheFirstMatch()
	{
		InputMapData map = new();
		InputActionButton first = map.BindButton("Fire");
		map.BindAxis("Fire");

		Assert.Same(first, map.FindAction("Fire"));
		Assert.Null(map.FindAction("fire"));
	}
}
