// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Shared;
using Polytoria.Shared.Settings;
using System;
using System.Collections.Generic;
using System.IO;

namespace Polytoria.Client.Settings;

public sealed class ClientSettingsService : SettingsServiceBase
{
	private const string RenderingMethodMigrationFileName = "rendering_method_migration";
	public static ClientSettingsService Instance { get; private set; } = null!;

	/// <summary>
	/// True if there was no settings file to load
	/// </summary>
	public bool IsFirstRun { get; private set; }

	protected override string SettingsFileName => "settings_client.json";
	protected override IReadOnlyDictionary<string, SettingDef> Registry => ClientSettingsRegistry.Definitions;

	public ClientSettingsService(string? dataDirectory = null) : base(dataDirectory)
	{
		Instance = this;
	}

	public void Load()
	{
		IsFirstRun = !File.Exists(SettingsPath);
		LoadFile();
		MigrateRenderingMethod();
		ApplyDefaults();

		if (!IsFirstRun)
		{
			GraphicsPresetManager.ApplyCurrentPreset(this);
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
				RenderingMethodOption renderingMethod = (RenderingMethodOption)ClientSettingsRegistry.Definitions[SharedSettingKeys.Graphics.RenderingMethod].ConvertToType(rawValue);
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
