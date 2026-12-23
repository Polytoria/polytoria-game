// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Attributes;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Polytoria.Datamodel;

[Instantiable]
public sealed partial class ModuleScript : Script
{
	internal int? CachedLuauResultRef { get; set; } = null;

	/// <summary>
	/// Completes when the module is done loading. Null if it isn't loading.
	/// </summary>
	internal TaskCompletionSource? LuauLoading;
	internal string? LuauLoadError;

	/// <summary>
	/// Modules this one is waiting for, contains duplicates if several threads wait for the same one.
	/// </summary>
	internal readonly List<ModuleScript> LuauWaitingFor = [];

	public override void EnterTree()
	{
		CheckSource();
		base.EnterTree();
	}

	internal void CheckSource()
	{
		if (!Root.Network.IsServer)
		{
			RequestSource();
		}
	}


	private void RequestSource()
	{
		Root.Network.ScriptSync.RequestSource(this);
	}
}
