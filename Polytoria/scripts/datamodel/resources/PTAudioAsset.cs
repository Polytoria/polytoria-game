// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Attributes;
using Polytoria.Shared.AssetLoaders;

namespace Polytoria.Datamodel.Resources;

[Instantiable]
public partial class PTAudioAsset : AudioAsset
{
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
		get;
		set
		{
			field = value;
			LoadResource();
			OnPropertyChanged();
		}
	} = 0;

	public override void LoadResource()
	{
		if (AudioID == 0) return;
		AssetLoader.Singleton.GetResource(
			new() { Type = ResourceType.Audio, ID = AudioID },
			InvokeResourceLoaded
		);
	}
}
