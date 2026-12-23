// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;

namespace Polytoria.Shared.AssetLoaders;

public static class TextureRectExtensions
{
	/// <summary>
	/// Show an image asset once it is loaded. Does nothing for ID 0 or if the rect is freed by then.
	/// </summary>
	public static void LoadImageAsset(this TextureRect rect, ResourceType type, uint id)
	{
		if (id == 0) return;

		AssetLoader.Singleton.GetResource(new() { Type = type, ID = id }, resource =>
		{
			if (GodotObject.IsInstanceValid(rect))
			{
				rect.Texture = (Texture2D)resource;
			}
		});
	}
}
