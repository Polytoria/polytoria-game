// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Creator.UI;
using Polytoria.Datamodel.Interfaces;
using Polytoria.Datamodel.Resources;

namespace Polytoria.Datamodel;

[Instantiable]
public sealed partial class Folder : Instance, IGroup
{
	private ImageAsset? _iconImage;
	private Color _iconTint = Colors.White;

	[NoSync]
	[Editable]
	public ImageAsset? IconImage
	{
		get => _iconImage;
		set
		{
			if (value == _iconImage)
				return; //nothing ever happens
#if CREATOR

			if (_iconImage != null)
			{
				_iconImage.ResourceLoaded -= OnIconAssetChanged;
				_iconImage.UnlinkFrom(this);
			}

			_iconImage = value;

			if (_iconImage == null)
			{
				OnIconAssetChanged(null);
				return;
			}
			else
			{
				_iconImage.LinkTo(this);
				_iconImage.ResourceLoaded += OnIconAssetChanged;
				if (_iconImage.IsResourceLoaded && _iconImage.Resource != null)
				{
					OnIconAssetChanged(_iconImage.Resource);
				}
				else
				{
					_iconImage.QueueLoadResource();
				}
			}
#else
			_folderIcon = value;
#endif
			OnPropertyChanged();
		}
	}

	[NoSync]
	[Editable]
	public Color IconTint
	{
		get => _iconTint;
		set
		{
			if (_iconTint == value)
				return;
			_iconTint = value;
#if CREATOR
			Explorer.RefreshTreeItem(this);
#endif
			OnPropertyChanged();
		}
	}

#if CREATOR
	private void OnIconAssetChanged(Resource? rsc)
	{
		Explorer.RefreshTreeItem(this);
	}
#endif
}
