// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Client.Settings;
using Polytoria.Datamodel;

namespace Polytoria.Client.UI.Chat;

public partial class BubbleChat : Node3D
{
	public const float BubbleHeightPlus = 4f;
	private BubbleStack? _bubbles;

	public Player TargetPlayer = null!;

	public override void _EnterTree()
	{
		TargetPlayer.Chatted.Connect(OnPlayerChatted);
		base._EnterTree();
	}

	public override void _ExitTree()
	{
		TargetPlayer.Chatted.Disconnect(OnPlayerChatted);
		base._ExitTree();
	}

	private void OnPlayerChatted(string msg)
	{
		if (TargetPlayer.IsMuted) return;
		if (!ClientSettingsService.Instance.Get<bool>(ClientSettingKeys.Chat.ChatEnabled)) return;

		if (TargetPlayer.Character != null)
		{
			Aabb? bounds = TargetPlayer.Character.GetOrCreateAttachment(CharacterModel.CharacterAttachmentEnum.Head).CalculateBounds();
			if (bounds.HasValue)
			{
				int decrease = 0;
				if (TargetPlayer.IsLocal)
				{
					decrease = 1;
				}
				Position = new Vector3(0, bounds.Value.Size.Y + BubbleHeightPlus - decrease, 0);
			}
		}

		_bubbles ??= BubbleStack.Create(this);
		_bubbles.AddBubble(msg);
	}
}
