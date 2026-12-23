// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Shared;
using System.Collections.Generic;

namespace Polytoria.Client.UI.Chat;

/// <summary>
/// Billboard with chat bubbles, only renders while there is a bubble to show
/// </summary>
public partial class BubbleStack : SpatialUIBase
{
	private const string ScenePath = "res://scenes/client/spatial/chat/bubble_stack.tscn";
	private const string BubbleItemPath = "res://scenes/client/spatial/chat/bubble_item.tscn";
	private const int BubbleCountLimit = 5;
	private readonly List<BubbleItem> _activeBubbles = [];

	[Export] private SubViewport _viewport = null!;
	[Export] private Control _itemContainer = null!;

	public static BubbleStack Create(Node parent)
	{
		BubbleStack stack = Globals.CreateInstanceFromScene<BubbleStack>(ScenePath);
		parent.AddChild(stack);
		return stack;
	}

	public void AddBubble(string content)
	{
		_viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.WhenVisible;
		SetProcess(true);

		BubbleItem item = Globals.CreateInstanceFromScene<BubbleItem>(BubbleItemPath);
		item.Content = content;
		_itemContainer.AddChild(item);

		_activeBubbles.Add(item);

		if (_activeBubbles.Count > BubbleCountLimit)
		{
			BubbleItem oldest = _activeBubbles[0];
			_activeBubbles.RemoveAt(0);
			if (IsInstanceValid(oldest))
			{
				oldest.Disappear();
			}
		}
	}

	public override void _Process(double delta)
	{
		if (_itemContainer.GetChildCount() > 0)
		{
			base._Process(delta);
			return;
		}

		// Draw the empty viewport once more, otherwise the last bubble flashes up before the next one
		_viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
		Visible = false;
		SetProcess(false);
	}
}
