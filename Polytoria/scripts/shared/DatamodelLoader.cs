// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Datamodel;
using Polytoria.Formats;
using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Script = Polytoria.Datamodel.Script;

namespace Polytoria.Shared;

public static class DatamodelLoader
{
	public static async Task LoadWorldFile(World root, string filePath, string? entryPath = null)
	{
		await LoadWorldBytes(root, File.ReadAllBytes(filePath), entryPath);
	}

	public static async Task<Instance?> LoadModelFile(World root, string filePath, Instance? parent = null)
	{
		return await LoadModelBytes(root, await File.ReadAllBytesAsync(filePath), parent);
	}

	public static async Task LoadWorldBytes(World root, byte[] data, string? entryPath = null)
	{
		PolyFileTypeEnum fileType = DetermineFileTypeFromBytes(data);
		PT.Print("Determined file type: ", fileType);
		if (fileType == PolyFileTypeEnum.PolyXML)
		{
			// XML Format
			await XmlFormat.LoadString(root, DecodeXml(data));
		}
		else if (fileType == PolyFileTypeEnum.Packed)
		{
			// Poly Format
			PackedFormat.LoadPackedWorld(root, data, entryPath);
		}
	}

	private static string DecodeXml(byte[] data)
	{
		// Skip the byte order mark
		return Encoding.UTF8.GetString(data[0] == 0xEF ? data.AsSpan(3) : data);
	}

	/// <summary>
	/// Reads a model file without creating its instances
	/// </summary>
	internal static Task<ParsedModel> ParseModel(byte[] data)
	{
		return Globals.RunInBackground(() =>
		{
			switch (DetermineFileTypeFromBytes(data))
			{
				case PolyFileTypeEnum.PolyXML:
					XmlFormat.GameItem item = XmlFormat.ParseContent(DecodeXml(data));
					return new ParsedModel(item.Name ?? "Model", item, null);
				case PolyFileTypeEnum.Packed:
					PackedFormat.ModelData? modelData = PackedFormat.ReadModelData(data);
					return new ParsedModel(modelData?.ModelName ?? "", null, modelData);
				default:
					return new ParsedModel("", null, null);
			}
		});
	}

	public static async Task<Instance?> LoadModelBytes(World root, byte[] data, Instance? parent = null, string? modelNameOverride = null)
	{
		return await LoadParsedModel(root, await ParseModel(data), parent, modelNameOverride);
	}

	internal static async Task<Instance?> LoadParsedModel(World root, ParsedModel model, Instance? parent = null, string? modelNameOverride = null)
	{
		parent ??= root.TemporaryContainer;

		string modelName = modelNameOverride ?? model.Name;
		string baseFolder = Globals.ToolboxFolderName + "/" + modelName + "/";

		if (model.XmlItem != null)
		{
			Instance? m = await XmlFormat.LoadModelItem(root, model.XmlItem, parent);

			if (m != null)
			{
				// iterate through scripts
				foreach (Instance item in m.GetDescendants())
				{
					item.ModelRoot = m;
					if (item is Script s)
					{
						string scriptPath = baseFolder + s.CreateLuaFileName();
						root.IO.WriteBytesToPath(scriptPath, s.Source.ToUtf8Buffer());
						s.LinkedScript = root.Assets.GetFileLinkByPath(scriptPath);
					}
				}
#if CREATOR
				// Save model to linked session
				if (root.LinkedSession != null)
				{
					string modelPath = baseFolder + modelName + ".model";
					root.LinkedSession.SaveModel(m, modelPath);
				}
#endif
			}
			return m;
		}
		else if (model.PackedData is PackedFormat.ModelData packedData)
		{
			Instance? packedModel = PackedFormat.LoadPackedModelData(root, packedData, parent);
			if (packedModel != null)
			{
#if CREATOR
				// Save model to linked session
				if (root.LinkedSession != null)
				{
					string modelPath = baseFolder + modelName + ".model";
					root.LinkedSession.SaveModel(packedModel, modelPath);
				}
#endif
				return packedModel;
			}
		}
		return null;
	}

	public static async Task<PolyFileTypeEnum> DetermineFileType(string filePath)
	{
		byte[] b = await File.ReadAllBytesAsync(filePath);
		return DetermineFileTypeFromBytes(b);
	}

	public static PolyFileTypeEnum DetermineFileTypeFromBytes(byte[] data)
	{
		if (data.Length <= 0) return PolyFileTypeEnum.Empty;
		if (data[0] == 0xEF || data[0] == 0x3C)
		{
			return PolyFileTypeEnum.PolyXML;
		}
		else
		{
			return PolyFileTypeEnum.Packed;
		}
	}
}

/// <summary>
/// A model file that has been read but not spawned. Neither item nor data is set if there is no model in it.
/// </summary>
internal sealed record ParsedModel(string Name, XmlFormat.GameItem? XmlItem, PackedFormat.ModelData? PackedData);

public enum PolyFileTypeEnum
{
	Packed,
	PolyXML,
	Empty
}
