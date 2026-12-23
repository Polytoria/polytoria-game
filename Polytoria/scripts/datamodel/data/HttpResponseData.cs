// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Attributes;
using Polytoria.Scripting;
using Polytoria.Shared;
using System.Collections.Generic;

namespace Polytoria.Datamodel.Data;

public partial class HttpResponseData : IScriptObject
{
	private string? _body;

	[ScriptProperty] public bool Success { get; internal set; }
	[ScriptProperty] public int StatusCode { get; internal set; }
	[ScriptProperty] public Dictionary<string, string>? Headers { get; internal set; }
	[ScriptProperty] public string Body => _body ??= PTHttpClient.DecodeText(Buffer);
	[ScriptProperty] public byte[] Buffer { get; internal set; } = [];
	[ScriptProperty] public bool Trusted { get; internal set; } = false;
}
