// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using MemoryPack;
using Polytoria.Attributes;
using Polytoria.Scripting;
using Polytoria.Utils;
using Polytoria.Utils.DTOs;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Polytoria.Datamodel.Data;

public partial class NetMessage : IScriptObject
{
	public Dictionary<string, string> Strings = [];
	public Dictionary<string, int> Ints = [];
	public Dictionary<string, float> Numbers = [];
	public Dictionary<string, bool> Bools = [];
	public Dictionary<string, Vector2> Vec2s = [];
	public Dictionary<string, Vector3> Vec3s = [];
	public Dictionary<string, Color> Colors = [];
	public Dictionary<string, Quaternion> Quaternions = [];
	public Dictionary<string, Variant> Variants = [];
	public Dictionary<string, Instance> Instances = [];
	public Dictionary<string, byte[]> Buffers = [];

	[ScriptMethod]
	public NetMessage AddString(string key, string value)
	{
		Strings.Add(key, value);

		return this;
	}

	[ScriptMethod]
	public NetMessage AddInt(string key, int value)
	{
		Ints.Add(key, value);

		return this;
	}

	[ScriptMethod]
	public NetMessage AddBool(string key, bool value)
	{
		Bools.Add(key, value);

		return this;
	}

	[ScriptMethod]
	public NetMessage AddNumber(string key, float value)
	{
		Numbers.Add(key, value);

		return this;
	}

	[ScriptMethod]
	public NetMessage AddVector2(string key, Vector2 value)
	{
		Vec2s.Add(key, value);

		return this;
	}

	[ScriptMethod]
	public NetMessage AddVector3(string key, Vector3 value)
	{
		Vec3s.Add(key, value);

		return this;
	}

	[ScriptMethod]
	public NetMessage AddColor(string key, Color value)
	{
		Colors.Add(key, value);

		return this;
	}

	[ScriptMethod]
	public NetMessage AddQuaternion(string key, Quaternion value)
	{
		Quaternions.Add(key, value);

		return this;
	}

	[ScriptMethod]
	public NetMessage AddVariant(string key, Variant value)
	{
		Variants.Add(key, value);

		return this;
	}

	[ScriptMethod]
	public NetMessage AddInstance(string key, Instance value)
	{
		Instances.Add(key, value);

		return this;
	}

	[ScriptMethod]
	public NetMessage AddBuffer(string key, byte[] buffer)
	{
		Buffers.Add(key, buffer);

		return this;
	}

	[ScriptMethod]
	public string? GetString(string key) => Strings.TryGetValue(key, out var value) ? value : null;

	[ScriptMethod]
	public int? GetInt(string key) => Ints.TryGetValue(key, out var value) ? value : (int?)null;

	[ScriptMethod]
	public float? GetNumber(string key) => Numbers.TryGetValue(key, out var value) ? value : (float?)null;

	[ScriptMethod]
	public bool? GetBool(string key) => Bools.TryGetValue(key, out var value) ? value : (bool?)null;

	[ScriptMethod]
	public Vector2? GetVector2(string key) => Vec2s.TryGetValue(key, out var value) ? value : (Vector2?)null;

	[ScriptMethod]
	public Vector3? GetVector3(string key) => Vec3s.TryGetValue(key, out var value) ? value : (Vector3?)null;

	[ScriptMethod]
	public Color? GetColor(string key) => Colors.TryGetValue(key, out var value) ? value : (Color?)null;

	[ScriptMethod]
	public Quaternion? GetQuaternion(string key) => Quaternions.TryGetValue(key, out var value) ? value : (Quaternion?)null;

	[ScriptMethod]
	public Variant? GetVariant(string key) => Variants.TryGetValue(key, out var value) ? value : (Variant?)null;

	[ScriptMethod]
	public Instance? GetInstance(string key) => Instances.TryGetValue(key, out var value) ? value : null;

	[ScriptMethod]
	public byte[]? GetBuffer(string key) => Buffers.TryGetValue(key, out var value) ? value : null;

	[ScriptMethod]
	public static NetMessage New()
	{
		return new NetMessage();
	}

	public byte[] Serialize()
	{
		NetMessagePayload payload = new()
		{
			Strings = Strings,
			Ints = Ints,
			Numbers = Numbers,
			Bools = Bools,
			Buffers = Buffers,
		};
		foreach ((string key, Vector2 v2) in Vec2s)
		{
			payload.Vec2s[key] = new Vector2Dto(v2);
		}
		foreach ((string key, Vector3 v3) in Vec3s)
		{
			payload.Vec3s[key] = new Vector3Dto(v3);
		}
		foreach ((string key, Color c) in Colors)
		{
			payload.Colors[key] = new ColorDto(c);
		}
		foreach ((string key, Quaternion q) in Quaternions)
		{
			payload.Quaternions[key] = new UnitQuaternionDto(q);
		}
		foreach ((string key, Variant v) in Variants)
		{
			payload.Variants[key] = new VariantDto(v);
		}
		foreach ((string key, Instance i) in Instances)
		{
			payload.Instances[key] = i.NetworkedObjectID;
		}
		return SerializeUtils.Serialize(payload);
	}

	public static async Task<NetMessage> Deserialize(byte[] rawdata, World world)
	{
		NetMessagePayload? payload = SerializeUtils.Deserialize<NetMessagePayload>(rawdata) ?? throw new Exception("Message is invalid");
		NetMessage msg = new()
		{
			Strings = payload.Strings,
			Ints = payload.Ints,
			Numbers = payload.Numbers,
			Bools = payload.Bools,
			Buffers = payload.Buffers,
		};
		foreach ((string key, Vector2Dto v2) in payload.Vec2s)
		{
			msg.Vec2s[key] = v2.ToVector2();
		}
		foreach ((string key, Vector3Dto v3) in payload.Vec3s)
		{
			msg.Vec3s[key] = v3.ToVector3();
		}
		foreach ((string key, ColorDto c) in payload.Colors)
		{
			msg.Colors[key] = c.ToColor();
		}
		foreach ((string key, UnitQuaternionDto q) in payload.Quaternions)
		{
			msg.Quaternions[key] = q.ToQuaternion();
		}
		foreach ((string key, VariantDto v) in payload.Variants)
		{
			msg.Variants[key] = v.ToVariant();
		}

		// Wait for all of them at once, each missing one would hold back the message for the full timeout otherwise
		NetworkedObject?[] instances = await Task.WhenAll(payload.Instances.Values.Select(id => FindInstance(world, id)));
		foreach ((string key, NetworkedObject? netobj) in payload.Instances.Keys.Zip(instances))
		{
			if (netobj is Instance i)
			{
				msg.Instances[key] = i;
			}
		}
		return msg;
	}

	private static Task<NetworkedObject?> FindInstance(World world, string netID)
	{
		// Instances that only exist on the sender have no ID
		if (netID == "") return Task.FromResult<NetworkedObject?>(null);
		return world.WaitForNetObjectAsync(netID);
	}

	[MemoryPackable]
	public partial class NetMessagePayload
	{
		public Dictionary<string, string> Strings = [];
		public Dictionary<string, int> Ints = [];
		public Dictionary<string, float> Numbers = [];
		public Dictionary<string, bool> Bools = [];
		public Dictionary<string, Vector2Dto> Vec2s = [];
		public Dictionary<string, Vector3Dto> Vec3s = [];
		public Dictionary<string, ColorDto> Colors = [];
		public Dictionary<string, UnitQuaternionDto> Quaternions = [];
		public Dictionary<string, VariantDto> Variants = [];
		public Dictionary<string, string> Instances = [];
		public Dictionary<string, byte[]> Buffers = [];
	}
}
