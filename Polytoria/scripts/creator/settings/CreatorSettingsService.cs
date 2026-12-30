// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Polytoria.Shared;
using Polytoria.Shared.Settings;

namespace Polytoria.Creator.Settings;

public sealed class CreatorSettingsService : SettingsServiceBase
{
	private const string OldSettingsFileName = "creator/creator_settings";
	private const string OldSettingsBackupFileName = "creator/creator_settings.old";
	private const string RenderingMethodMigrationFileName = "creator/rendering_method_migration";
	public static CreatorSettingsService Instance { get; private set; } = null!;

	private static readonly Dictionary<string, string> OldToNewKeyMap = new()
	{
		["Creator.OpenWebAfterPublish"] = CreatorSettingKeys.Creator.OpenWebAfterPublish,
		["Interface.UIScale"] = CreatorSettingKeys.Interface.UiScale,
		["Interface.UseFullscreen"] = SharedSettingKeys.Display.Fullscreen,
		["Backup.MaxBackupCount"] = CreatorSettingKeys.Backup.MaxBackupCount,
		["Backup.BackupInterval"] = CreatorSettingKeys.Backup.BackupInterval,
		["CodeEditor.PreferredEditor"] = CreatorSettingKeys.CodeEditor.PreferredEditor,
		["CodeEditor.IndentationMode"] = CreatorSettingKeys.CodeEditor.IndentationMode,
		["CodeEditor.IndentationSize"] = CreatorSettingKeys.CodeEditor.IndentationSize,
		["Graphics.VSync"] = SharedSettingKeys.Display.VSync,
		["Graphics.RenderingMethod"] = SharedSettingKeys.Graphics.RenderingMethod,
		["Popups.CloseModelWarning"] = CreatorSettingKeys.Popups.CloseModelWarning,
		["Popups.MoveFileConfirmation"] = CreatorSettingKeys.Popups.MoveFileConfirmation,
		["Popups.CloseTabWarning"] = CreatorSettingKeys.Popups.CloseTabWarning,
	};

	protected override string SettingsFileName => "creator/creator_settings.json";
	protected override IReadOnlyDictionary<string, SettingDef> Registry => CreatorSettingsRegistry.Definitions;

	public CreatorSettingsService(string? dataDirectory = null) : base(dataDirectory)
	{
		Instance = this;
	}

	public void Load()
	{
		MigrateFromOldFormat();
		LoadFile();
		MigrateRenderingMethod();
		ApplyDefaults();

		if (!File.Exists(SettingsPath))
			GraphicsPresetManager.SelectPreset(this, GraphicsPreset.Medium);
	}

	private void MigrateFromOldFormat()
	{
		string oldFilePath = ResolvePath(OldSettingsFileName);

		if (!File.Exists(oldFilePath))
			return;

		PT.Print("Migrating creator settings from old format");

		try
		{
			string oldJson = File.ReadAllText(oldFilePath);
			var oldData = JsonSerializer.Deserialize(oldJson, MigrationJSONGenerationContext.Default.DictionaryStringString);

			if (oldData == null || oldData.Count == 0)
				return;

			var newData = new Dictionary<string, object?>();

			if (oldData.TryGetValue("Graphics.PostProcessing", out string? postProcessingStr)
				&& bool.TryParse(postProcessingStr, out bool postProcessing))
			{
				newData[SharedSettingKeys.PostProcessing.Glow] = postProcessing;
				newData[SharedSettingKeys.PostProcessing.Ssao] = postProcessing;
			}

			if (oldData.TryGetValue("Graphics.PhotoMode", out string? photoModeStr)
				&& bool.TryParse(photoModeStr, out bool photoMode) && photoMode)
			{
				newData[SharedSettingKeys.PostProcessing.Ssr] = true;
				newData[SharedSettingKeys.PostProcessing.Sdfgi] = true;
				newData[SharedSettingKeys.PostProcessing.Ssil] = true;
			}

			foreach ((string oldKey, string oldValue) in oldData)
			{
				if (!OldToNewKeyMap.TryGetValue(oldKey, out string? newKey))
					continue;

				if (!CreatorSettingsRegistry.Definitions.TryGetValue(newKey, out var def))
					continue;

				newData[newKey] = SettingsFileUtility.ParseStringValue(oldValue, def);
			}

			if (newData.Count == 0)
				return;

			if (!SettingsFileUtility.Save(SettingsPath, newData))
				return;

			File.Move(oldFilePath, ResolvePath(OldSettingsBackupFileName), overwrite: true);

			PT.Print("Migrated creator settings from old format");
		}
		catch (Exception e)
		{
			PT.PrintErr($"Failed to migrate creator settings: {e}");
		}
	}

	private void MigrateRenderingMethod()
	{
		string migrationPath = ResolvePath(RenderingMethodMigrationFileName);
		if (File.Exists(migrationPath))
		{
			return;
		}

		try
		{
			if (_values.TryGetValue(SharedSettingKeys.Graphics.RenderingMethod, out object? rawValue))
			{
				RenderingMethodOption renderingMethod = (RenderingMethodOption)CreatorSettingsRegistry.Definitions[SharedSettingKeys.Graphics.RenderingMethod].ConvertToType(rawValue);
				PT.Print("Current rendering method: " + renderingMethod);
				if (renderingMethod == RenderingMethodOption.Standard)
				{
					Set(SharedSettingKeys.Graphics.RenderingMethod, RenderingMethodOption.Auto);
					PT.Print("Migrated rendering method setting to Auto");
				}
				else
				{
					PT.Print("No migration needed for rendering method");
				}
			}

			Directory.CreateDirectory(Path.GetDirectoryName(migrationPath)!);
			File.WriteAllText(migrationPath, Globals.AppVersion);
		}
		catch (Exception e)
		{
			PT.PrintErr("Failed to migrate rendering method setting: " + e);
		}
	}

	protected override void OnAfterSet(string key, object normalizedValue)
	{
		GraphicsPresetManager.HandlePresetChange(this, key, normalizedValue);
	}
}

[JsonSerializable(typeof(Dictionary<string, string>))]
internal partial class MigrationJSONGenerationContext : JsonSerializerContext { }
