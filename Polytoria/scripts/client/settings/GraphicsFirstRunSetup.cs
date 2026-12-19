// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Datamodel;
using Polytoria.Shared;
using Polytoria.Shared.Settings;

namespace Polytoria.Client.Settings;

public static class GraphicsFirstRunSetup
{
	public static void Run(ClientSettingsService settings, ClientEntry? entry = null)
	{
		GraphicsPreset autoPreset = GraphicsAutoDetector.Detect();
		settings.Set(SharedSettingKeys.Graphics.Preset, autoPreset);
		PT.Print("Graphics auto-detection selected preset: " + autoPreset);

		settings.Save();

		if (entry != null)
		{
			GraphicsBenchmarker benchmarker = new();
			entry.AddChild(benchmarker);
			entry.NetworkEssentialsReady += () => SetupBenchmark(settings, benchmarker);
		}
	}

	private static void SetupBenchmark(ClientSettingsService settings, GraphicsBenchmarker benchmarker)
	{
		World? world = World.Current;
		if (world == null)
		{
			PT.PrintErr("Cannot profile graphics because there is no world");
			return;
		}

		void StartProfile()
		{
			GraphicsPreset current = settings.Get<GraphicsPreset>(SharedSettingKeys.Graphics.Preset);
			if (current == GraphicsPreset.Custom)
			{
				benchmarker.QueueFree();
				return;
			}

			PT.Print("Starting graphics benchmark...");
			benchmarker.Start();
			benchmarker.Finished += (avgFps) =>
			{
				PT.Print($"Graphics benchmark finished. Average FPS: {avgFps}");
				if (avgFps <= 40f)
				{
					GraphicsPreset lower = current switch
					{
						GraphicsPreset.Ultra => GraphicsPreset.High,
						GraphicsPreset.High => GraphicsPreset.Medium,
						GraphicsPreset.Medium => GraphicsPreset.Low,
						_ => current
					};
					settings.Set(SharedSettingKeys.Graphics.Preset, lower);
				}
				else if (avgFps >= 55f)
				{
					GraphicsPreset higher = current switch
					{
						GraphicsPreset.Low => GraphicsPreset.Medium,
						GraphicsPreset.Medium => GraphicsPreset.High,
						_ => current
					};
					settings.Set(SharedSettingKeys.Graphics.Preset, higher);
				}
				benchmarker.QueueFree();
			};
		}

		if (world.IsLoaded)
			StartProfile();
		else
			world.Loaded.Connect(StartProfile);
	}
}
