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
	private uint _assetID;
	private ImageAsset? _texture;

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
		get => _texture;
		set
		{
			Assign(ref _texture, value, this, TextureLoaded);
			if (_texture != null)
			{
				if (_texture.IsResourceLoaded && _texture.Resource != null)
				{
					TextureLoaded(_texture.Resource);
				}
				else
				{
					_texture.QueueLoadResource();
				}
			}

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public uint AssetID
	{
		get => _assetID;
		set
		{
			_assetID = value;
			LoadResource();
			OnPropertyChanged();
		}
	}

	public override void LoadResource()
	{
		uint requestedID = AssetID;
		AssetLoader.Singleton.GetResource(
			new() { Type = ResourceType.Mesh, ID = requestedID },
			resource =>
			{
				// A slow download can finish after another mesh was requested
				if (AssetID == requestedID) InvokeResourceLoaded(resource);
			}
		);
		Texture?.LoadResource();
	}

	private void TextureLoaded(Resource resource)
	{
		OnPropertyChanged();
	}
}
