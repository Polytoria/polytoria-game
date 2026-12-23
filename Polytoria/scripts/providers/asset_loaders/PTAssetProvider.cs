// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
#if CREATOR
using Polytoria.Creator.Utils;
#endif
using Polytoria.Shared;
using Polytoria.Shared.AssetLoaders;
using Polytoria.Utils;
using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace Polytoria.Providers.AssetLoaders;

public class PTAssetProvider : IAssetProvider
{
	private const string RootUrl = Globals.ApiEndpoint + "v1/assets/";
	private const string ServeURL = RootUrl + "serve/";
	private const string ServeMeshURL = RootUrl + "serve-mesh/";
	private const string ServeAudioURL = RootUrl + "serve-audio/";
	private readonly PTHttpClient _client = new();

	public async Task<CacheItem> LoadResource(CacheItem item)
	{
#if CREATOR
		_client.DefaultRequestHeaders["Authorization"] = PolyCreatorAPI.Token;
#endif

		string url = GetAssetServeURL(item.ID, item.Type);
		ServeResponse response = await _client.GetFromJsonAsync(url, ServeResponseGenerationContext.Default.ServeResponse);
		item.DirectURL = response.Url;

		if (Globals.IsHeadless && item.Type is not (ResourceType.Mesh or ResourceType.Audio))
		{
			// Images are never displayed, so don't download and keep them
			using Image placeholder = Image.CreateEmpty(1, 1, false, Image.Format.Rgba8);
			item.Resource = ImageTexture.CreateFromImage(placeholder);
			return item;
		}

		byte[] buffer = await _client.GetByteArrayAsync(response.Url);
		item.SizeBytes = buffer.LongLength;

		CacheItem result;
		switch (item.Type)
		{
			case ResourceType.Mesh:
				result = await LoadMesh(item, buffer);
				break;
			case ResourceType.Audio:
				{
					item.Resource = new AudioStreamMP3() { Data = buffer };
					result = item;
					break;
				}
			case ResourceType.Asset:
			case ResourceType.Decal:
			case ResourceType.AssetThumbnail:
			case ResourceType.PlaceThumbnail:
			case ResourceType.PlaceIcon:
			case ResourceType.UserThumbnail:
			case ResourceType.UserHeadshot:
			case ResourceType.GuildThumbnail:
			case ResourceType.GuildBanner:
				{
					(Image image, Image.AlphaMode alphaMode) = await Globals.RunInBackground(() => DecodeImage(buffer, item.Resize));
					ImageTexture texture = ImageTexture.CreateFromImage(image);
					item.Resource = texture;
					texture?.SetAlphaMode(alphaMode); // null if the image couldn't be decoded
					result = item;
					image.Dispose();
					break;
				}
			default: throw new NotImplementedException();
		}

		return result;
	}

	public string GetAssetServeURL(uint id, ResourceType itemType)
	{
		string url = itemType switch
		{
			ResourceType.Mesh => ServeMeshURL + id,
			ResourceType.Asset => ServeURL + id + "/asset",
			ResourceType.Decal => ServeURL + id + "/decal",
			ResourceType.Audio => ServeAudioURL + id,
			ResourceType.AssetThumbnail => ServeURL + id + "/assetThumbnail",
			ResourceType.PlaceThumbnail => ServeURL + id + "/placeThumbnail",
			ResourceType.PlaceIcon => ServeURL + id + "/placeIcon",
			ResourceType.UserThumbnail => ServeURL + id + "/userAvatar",
			ResourceType.UserHeadshot => ServeURL + id + "/userAvatarHeadshot",
			ResourceType.GuildThumbnail => ServeURL + id + "/guildIcon",
			ResourceType.GuildBanner => ServeURL + id + "/guildBanner",
			_ => throw new NotImplementedException()
		};

		return url;
	}

	public void Dispose() { }

	private static async Task<CacheItem> LoadMesh(CacheItem item, byte[] buffer)
	{
		Node3D scene = await Globals.RunInBackground(() =>
		{
			using GltfDocument document = new();
			using GltfState state = new() { CreateAnimations = true };
			if (Globals.IsHeadless)
			{
				state.HandleBinaryImageMode = GltfState.HandleBinaryImageModeEnum.DiscardTextures;
			}

			document.AppendFromBuffer(buffer, null, state);

			return (Node3D)document.GenerateScene(state);
		});

		try
		{
			// Remove arbitrary nodes that may come with the GLTF (eg. Rigidbodies)
			RemoveNonMeshNodes(scene);

			if (!Globals.IsHeadless)
			{
				await SetupMipmaps(scene);
			}
			FixNegScaleMeshes(scene);
		}
		catch
		{
			scene.Free();
			throw;
		}

		TaskCompletionSource<PackedScene> callback = new();

		Callable.From(() =>
		{
			try
			{
				PackedScene mesh = new();
				mesh.Pack(scene);
				callback.SetResult(mesh);
			}
			catch (Exception ex)
			{
				callback.SetException(ex);
			}
			finally
			{
				scene.Free();
			}
		}).CallDeferred();

		item.Resource = await callback.Task;

		return item;
	}

	private static (Image Image, Image.AlphaMode AlphaMode) DecodeImage(byte[] buffer, Vector2I? resize)
	{
		Image image = new();
		image.LoadPngFromBuffer(buffer);

		if (resize != null)
		{
			image.Resize(resize.Value.X, resize.Value.Y, Image.Interpolation.Lanczos);
		}

		return (image, GenerateMipmaps(image));
	}

	private static Image.AlphaMode GenerateMipmaps(Image image)
	{
		Image.AlphaMode alphaMode = image.DetectAlpha();
		if (alphaMode != Image.AlphaMode.None)
		{
			image.FixAlphaEdges();
		}
		image.GenerateMipmaps();
		return alphaMode;
	}

	private static void RemoveNonMeshNodes(Node node)
	{
		foreach (Node child in node.GetChildren())
		{
			RemoveNonMeshNodes(child); // recurse first

			if (child is not (MeshInstance3D or Skeleton3D or AnimationPlayer or AnimationTree or BoneAttachment3D) &&
				child.GetType() != typeof(Node3D))
			{
				child.Free();
			}
		}
	}

	/// <summary>
	/// Set the mipmap texture filter for all materials and generate the mipmaps of their albedo textures
	/// </summary>
	private static async Task SetupMipmaps(Node scene)
	{
		// Surfaces often share a material, and materials a texture
		HashSet<BaseMaterial3D> materials = [];
		CollectMaterials(scene, materials);

		Dictionary<ImageTexture, Image> images = [];
		foreach (BaseMaterial3D material in materials)
		{
			material.TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmaps;

			if (material.AlbedoTexture is ImageTexture source && !images.ContainsKey(source))
			{
				images.Add(source, source.GetImage());
			}
		}

		if (images.Count == 0) return;

		await Globals.RunInBackground(() =>
		{
			foreach (Image image in images.Values)
			{
				GenerateMipmaps(image);
			}
			return true;
		});

		Dictionary<ImageTexture, ImageTexture> mipmapped = [];
		foreach ((ImageTexture source, Image image) in images)
		{
			mipmapped.Add(source, ImageTexture.CreateFromImage(image));
			image.Dispose();
		}

		foreach (BaseMaterial3D material in materials)
		{
			if (material.AlbedoTexture is ImageTexture source)
			{
				material.AlbedoTexture = mipmapped[source];
			}
		}
	}

	private static void CollectMaterials(Node node, HashSet<BaseMaterial3D> materials)
	{
		foreach (Node child in node.GetChildren())
		{
			CollectMaterials(child, materials);

			if (child is MeshInstance3D meshInstance)
			{
				for (int s = 0; s < meshInstance.Mesh.GetSurfaceCount(); s++)
				{
					if (meshInstance.GetActiveMaterial(s) is BaseMaterial3D material)
					{
						materials.Add(material);
					}
				}
			}
		}
	}

	private static void FixNegScaleMeshes(Node node)
	{
		foreach (Node child in node.GetChildren())
		{
			FixNegScaleMeshes(child);

			if (child is MeshInstance3D meshInstance && meshInstance.Mesh is ArrayMesh original && meshInstance.Basis.Determinant() < 0 && original.GetBlendShapeCount() == 0)
			{
				ArrayMesh mesh = new();

				for (int s = 0; s < original.GetSurfaceCount(); s++)
				{
					Godot.Collections.Array arrays = original.SurfaceGetArrays(s);
					Material material = original.SurfaceGetMaterial(s);

					if (material is BaseMaterial3D baseMaterial && baseMaterial.CullMode == BaseMaterial3D.CullModeEnum.Disabled)
					{
						Vector3[] normals = arrays[(int)Mesh.ArrayType.Normal].AsVector3Array();
						for (int i = 0; i < normals.Length; i++)
						{
							normals[i] = -normals[i];
						}
						arrays[(int)Mesh.ArrayType.Normal] = normals;
					}

					mesh.AddSurfaceFromArrays(original.SurfaceGetPrimitiveType(s), arrays);
					mesh.SurfaceSetMaterial(s, material);
				}

				meshInstance.Mesh = mesh;
			}
		}
	}
}

internal struct ServeResponse
{
	[JsonPropertyName("url")]
	public string Url { get; set; }
}

[JsonSerializable(typeof(ServeResponse))]
[JsonSerializable(typeof(string))]
internal partial class ServeResponseGenerationContext : JsonSerializerContext { }
