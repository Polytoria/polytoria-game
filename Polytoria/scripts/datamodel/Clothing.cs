// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Datamodel.Resources;

namespace Polytoria.Datamodel;

[Instantiable]
public partial class Clothing : Instance
{
	private PolytorianModel? _target;

	internal Texture2D? ClothTexture;

	[Editable, ScriptProperty]
	public ImageAsset? Image
	{
		get;
		set
		{
			if (field != null && field != value)
			{
				field.ResourceLoaded -= OnResourceLoaded;
				field.UnlinkFrom(this);
			}

			field = value;
			ClothTexture = null;
			if (field != null)
			{
				field.LinkTo(this);
				field.ResourceLoaded += OnResourceLoaded;
				if (field.IsResourceLoaded && field.Resource != null)
				{
					OnResourceLoaded(field.Resource);
				}
				else
				{
					field.QueueLoadResource();
				}
			}

			OnPropertyChanged();
		}
	}

	private void OnResourceLoaded(Resource resource)
	{
		if (resource is Texture2D txt2d)
		{
			ClothTexture = txt2d;
			NotifyCharacter();
		}
	}

	private void NotifyCharacter()
	{
		_target?.QueueRenderCloth();
	}

	public override void EnterTree()
	{
		base.EnterTree();
		if (Parent is PolytorianModel c)
		{
			_target = c;
			NotifyCharacter();
		}
	}

	public override void PostIndexMove()
	{
		NotifyCharacter();
		base.PostIndexMove();
	}

	public override void ExitTree()
	{
		base.ExitTree();
		NotifyCharacter();
		_target = null;
	}
}
