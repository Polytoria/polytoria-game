// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using MemoryPack;
using Polytoria.Attributes;
using Polytoria.Datamodel.Interfaces;
using Polytoria.Enums;
using Polytoria.Scripting;

namespace Polytoria.Datamodel.Data;

[MemoryPackable]
public partial struct ShadowLayer : IScriptObject, IData
{
	[MemoryPackAllowSerialize]
	[ScriptProperty]
	public Color Color { get; set; } = new(0, 0, 0, 0.2f);

	[MemoryPackAllowSerialize]
	[ScriptProperty]
	public Vector2 Offset { get; set; } = new(0, 4);

	[ScriptProperty]
	public float Radius
	{
		get;
		set => field = Mathf.Max(0, value);
	} = 8;

	[ScriptProperty]
	public float Spread
	{
		get;
		set => field = Mathf.Max(0, value);
	}

	[ScriptProperty]
	public BlendModeEnum BlendMode { get; set; } = BlendModeEnum.Mix;

	public ShadowLayer() { }

	[ScriptMethod]
	public static ShadowLayer New()
	{
		return new ShadowLayer();
	}

	object IData.Clone() => new ShadowLayer
	{
		Color = Color,
		Offset = Offset,
		Radius = Radius,
		Spread = Spread,
		BlendMode = BlendMode,
	};
}
