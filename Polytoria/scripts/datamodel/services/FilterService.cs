// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Shared;
using Polytoria.Utils;
using System;
using System.Threading.Tasks;

namespace Polytoria.Datamodel.Services;

[Static("Filter"), ExplorerExclude]
[SaveIgnore]
public sealed partial class FilterService : Instance
{
	private static readonly ProfanityListLoader _loader = new(DownloadList, sec => Globals.Singleton.WaitAsync(sec));

	public static event Action? Loaded
	{
		add => _loader.Loaded += value;
		remove => _loader.Loaded -= value;
	}

	public override void Init()
	{
		base.Init();
		LoadFilter();
	}

	private static Task<string> DownloadList()
	{
		return OS.HasFeature("offline") ? Task.FromResult("swear") : PolyAPI.GetProfanityList();
	}

	private static void LoadFilter()
	{
		if (!Globals.GDAvailable) return;

		// Scripts can log from other threads, but the loader and its Loaded handlers belong to the main thread
		PT.CallOnMainThread(() => _ = _loader.Load());
	}

	[ScriptMethod]
	public static string Filter(string input)
	{
		if (string.IsNullOrEmpty(input)) return string.Empty;
		if (_loader.Matcher is ProfanityMatcher matcher) return matcher.Filter(input);

		LoadFilter();
		if (World.Current?.IsLocalTest == true) return input;
		return new string('*', input.Length);
	}

	/// <summary>
	/// Filter a text that is shown in the world. Extra spaces are dropped, published texts are laid out without them
	/// </summary>
	internal static string FilterShownText(string text) => TextUtils.CollapseSpaces(Filter(text));
}
