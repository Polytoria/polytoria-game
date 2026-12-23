// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.


using Godot;
using Polytoria.Datamodel;

namespace Polytoria.Client.UI.Chat;

public partial class BubbleText : Node3D
{
	private float yOffset = -1f;
	private BubbleStack? _bubbles;

	public VoiceBox TargetBox = null!;

	public override void _EnterTree()
	{
		TargetBox.CreateChatBubble.Connect(OnChat);
		base._EnterTree();
	}

	public override void _ExitTree()
	{
		TargetBox.CreateChatBubble.Disconnect(OnChat);
		base._ExitTree();
	}

	private void OnChat(string msg)
	{
		if (TargetBox != null)
		{
			Position = new Vector3(0, TargetBox.CalculateBounds().Size.Y * 1.5f + yOffset, 0);
		}

		_bubbles ??= BubbleStack.Create(this);
		_bubbles.AddBubble(msg);
	}
}
