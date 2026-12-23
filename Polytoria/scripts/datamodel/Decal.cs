// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Datamodel.Resources;

namespace Polytoria.Datamodel;

[Instantiable]
public sealed partial class Decal : Dynamic
{
	private Godot.Decal _decal = null!;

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
			OnResourceLoaded(null);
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


	[Editable, ScriptProperty, DefaultValue(1)]
	public float Energy
	{
		get;
		set
		{
			field = value;
			_decal.EmissionEnergy = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public Color Color
	{
		get;
		set
		{
			field = value;
			_decal.Modulate = value;
			OnPropertyChanged();
		}
	} = new(1, 1, 1);

	public override void Init()
	{
		_decal = new()
		{
			Size = Vector3.One,
			CullMask = 1
		};
		GDNode.AddChild(_decal, @internal: Node.InternalMode.Back);
		Energy = 1;

		base.Init();
	}

	internal override void OnNodeSizeChanged(Vector3 newSize)
	{
		_decal.Scale = newSize;
		base.OnNodeSizeChanged(newSize);
	}

	private void OnResourceLoaded(Resource? tex)
	{
		_decal.TextureAlbedo = (Texture2D?)tex ?? null;
	}
}
