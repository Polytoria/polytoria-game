// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Attributes;
using Polytoria.Shared.AssetLoaders;

namespace Polytoria.Datamodel.Resources;

[Instantiable]
public partial class PTAudioAsset : AudioAsset
{
	private uint _audioID = 0;

	[ScriptMethod]
	public static PTAudioAsset FromID([ScriptingCaller] Script caller, uint id)
	{
		PTAudioAsset asset = (PTAudioAsset)NetworkedObject.NewFromScript(caller, "PTAudioAsset")!;
		asset.AudioID = id;
		return asset;
	}

	[Editable, ScriptProperty]
	public uint AudioID
	{
		get => _audioID;
		set
		{
			_audioID = value;
			LoadResource();
			OnPropertyChanged();
		}
	}

	public override void LoadResource()
	{
		uint requestedID = AudioID;
		if (requestedID == 0) return;
		AssetLoader.Singleton.GetResource(
			new() { Type = ResourceType.Audio, ID = requestedID },
			resource =>
			{
				// A slow download can finish after another audio was requested
				if (AudioID == requestedID) InvokeResourceLoaded(resource);
			}
		);
	}
}
