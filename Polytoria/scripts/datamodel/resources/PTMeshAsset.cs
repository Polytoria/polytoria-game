// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Shared.AssetLoaders;

namespace Polytoria.Datamodel.Resources;

[Instantiable]
public partial class PTMeshAsset : MeshAsset
{
	[ScriptMethod]
	public static PTMeshAsset FromID([ScriptingCaller] Script caller, uint id)
	{
		PTMeshAsset asset = (PTMeshAsset)NetworkedObject.NewFromScript(caller, "PTMeshAsset")!;
		asset.AssetID = id;
		return asset;
	}

	[Editable, ScriptProperty]
	public ImageAsset? Texture
	{
		get;
		set
		{
			if (field != null && field != value)
			{
				field.UnlinkFrom(this);
				field.ResourceLoaded -= TextureLoaded;
			}

			field = value;
			if (field != null)
			{
				field.LinkTo(this);
				field.ResourceLoaded += TextureLoaded;
				if (field.IsResourceLoaded && field.Resource != null)
				{
					TextureLoaded(field.Resource);
				}
				else
				{
					field.QueueLoadResource();
				}
			}

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public uint AssetID
	{
		get;
		set
		{
			field = value;
			LoadResource();
			OnPropertyChanged();
		}
	}

	public override void LoadResource()
	{
		AssetLoader.Singleton.GetResource(
			new() { Type = ResourceType.Mesh, ID = AssetID },
			InvokeResourceLoaded
		);
		Texture?.LoadResource();
	}

	private void TextureLoaded(Resource resource)
	{
		OnPropertyChanged();
	}
}
