// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Schemas.API;
using Polytoria.Shared;
using Polytoria.Shared.AssetLoaders;
using Polytoria.Utils;
using System;

namespace Polytoria.Mobile.UI;

public partial class UserHeadshotCard : Node
{
	[Export] public uint UserID;

	[Export] private TextureRect _imageRect = null!;
	[Export] private Label _usernameLabel = null!;

	public override void _Ready()
	{
		_imageRect.Texture = null;
		_usernameLabel.Text = "";
		LoadUserCard();
	}

	public async void LoadUserCard()
	{
		_imageRect.LoadImageAsset(ResourceType.UserHeadshot, UserID);

		try
		{
			APIUserInfo userData = await PolyAPI.GetUserFromID((int)UserID);

			if (IsInstanceValid(this))
			{
				_usernameLabel.Text = userData.Username;
			}
		}
		catch (Exception ex)
		{
			PT.PrintErr(ex);
		}
	}
}
