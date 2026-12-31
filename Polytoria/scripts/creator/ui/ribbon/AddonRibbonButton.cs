// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Datamodel.Resources;
using Polytoria.Shared;
using static Polytoria.Datamodel.Creator.CreatorAddons;

namespace Polytoria.Creator.UI;

public sealed partial class AddonRibbonButton : MenuButton
{
	public required AddonObject Addon { get; init; }

	private readonly TextureRect _icon = new()
	{
		AnchorRight = 1,
		AnchorBottom = 1,
		OffsetTop = 4,
		OffsetBottom = -20,
		MouseFilter = MouseFilterEnum.Ignore,
		ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
		StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered
	};

	private readonly Label _label = new()
	{
		AnchorTop = 1,
		AnchorRight = 1,
		AnchorBottom = 1,
		GrowVertical = GrowDirection.Begin,
		HorizontalAlignment = HorizontalAlignment.Center,
		VerticalAlignment = VerticalAlignment.Bottom,
		TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
		ClipText = true
	};

	private PTImageAsset? _asset;

	public override void _Ready()
	{
		CustomMinimumSize = new(62, 0);
		Flat = false;
		AddChild(_icon);
		AddChild(_label);

		PopupMenu popup = GetPopup();
		AboutToPopup += () =>
		{
			popup.Clear();
			foreach (AddonToolItem item in Addon.ToolItems)
			{
				popup.AddItem(item.Text);
			}
		};
		popup.IndexPressed += index => Addon.ToolItems[(int)index].Pressed.Invoke();
	}

	public void Refresh()
	{
		_label.Text = Addon.AddonName;

		_asset?.ResourceLoaded -= SetIcon;
		_asset = Addon.AddonIcon;
		_asset?.ResourceLoaded += SetIcon;

		SetIcon(_asset?.Resource);
	}

	public override void _ExitTree()
	{
		_asset?.ResourceLoaded -= SetIcon;
	}

	private void SetIcon(Resource? resource)
	{
		_icon.Texture = resource as Texture2D ?? Globals.LoadUIIcon("settings");
	}
}
