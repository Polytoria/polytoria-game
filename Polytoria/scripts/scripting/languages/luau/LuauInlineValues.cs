// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Scripting.Datatypes;
using Polytoria.Scripting.Libraries;
using System;
using System.Text.Json;

namespace Polytoria.Scripting.Luau;

public sealed partial class LuauProvider
{
	internal static int ComponentTag(Type type) => type == typeof(PTVector2) ? Vector2Tag
		: type == typeof(PTColor) ? ColorTag
		: type == typeof(PTQuaternion) ? QuaternionTag : 0;

	// Fast paths for the numeric New overloads. Unknown argument shapes still use
	// the ordinary method binder (including its optional and conversion rules).
	internal bool TryConstructInline(LuaState state, int tag, int count)
	{
		if (count > 4) return false;
		Span<float> args = stackalloc float[4];
		for (int i = 0; i < count; i++)
		{
			if (!state.IsNumber(i + 1)) return false;
			args[i] = (float)state.ToNumber(i + 1);
		}

		switch (tag)
		{
			case ColorTag when count is 0 or 1 or 3 or 4:
				float r = count == 0 ? 0 : args[0];
				PushValueToLua(state, new Color(r, count < 3 ? r : args[1], count < 3 ? r : args[2], count == 4 ? args[3] : 1));
				return true;
			case Vector2Tag when count <= 2:
				float x = count == 0 ? 0 : args[0];
				PushValueToLua(state, new Vector2(x, count == 2 ? args[1] : x));
				return true;
			case QuaternionTag when count is 0 or 4:
				PushValueToLua(state, count == 0 ? Quaternion.Identity : new Quaternion(args[0], args[1], args[2], args[3]));
				return true;
			default:
				return false;
		}
	}

	internal void PushParsedJson(LuaState state, string json)
	{
		using JsonDocument doc = JsonDocument.Parse(json);
		// JsonDocument uses the default maximum depth of 64. One table is held on the
		// VM stack per nested container, plus the leaf value and room for userdata.
		state.CheckStack(68);
		PushJsonElement(state, doc.RootElement);
	}

	private void PushJsonElement(LuaState state, JsonElement value)
	{
		switch (value.ValueKind)
		{
			case JsonValueKind.Array:
				state.NewTable(value.GetArrayLength());
				int index = 1;
				foreach (JsonElement element in value.EnumerateArray())
				{
					PushJsonElement(state, element);
					state.RawSetInteger(-2, index++);
				}
				break;
			case JsonValueKind.Object:
				state.NewTable(0, value.GetPropertyCount());
				foreach (JsonProperty property in value.EnumerateObject())
				{
					PushJsonElement(state, property.Value);
					state.SetField(-2, property.Name);
				}
				break;
			case JsonValueKind.String:
				state.PushString(value.GetString()!);
				break;
			case JsonValueKind.Number:
				// Match LuaLibJSON.Parse's decimal precision and range.
				state.PushNumber((double)value.GetDecimal());
				break;
			case JsonValueKind.True or JsonValueKind.False:
				state.PushBoolean(value.GetBoolean());
				break;
			default:
				PushValueToLua(state, JSONNull.Value);
				break;
		}
	}

	// Work on a copy of the tagged payload. Never keep a pointer across a VM call.
	// Non-numeric assignments still go through normal property conversion and diagnostics.
	internal static bool TryAccessComponent(LuaState state, int tag, char key, bool write)
	{
		int axis = tag == ColorTag
			? key switch { 'R' => 0, 'G' => 1, 'B' => 2, 'A' => 3, _ => -1 }
			: key switch { 'X' => 0, 'Y' => 1, 'Z' => 2, 'W' => 3, _ => -1 };
		if (axis < 0 || (tag == Vector2Tag && axis > 1) || (write && !state.IsNumber(3))) return false;

		float number = write ? (float)state.ToNumber(3) : 0;
		IntPtr ptr = state.ToUserDataTagged(1, tag);
		if (ptr == IntPtr.Zero) return false;

		switch (tag)
		{
			case ColorTag:
				Color color = ReadInline<Color>(ptr);
				if (!write) state.PushNumber(color[axis]);
				else
				{
					color[axis] = number;
					WriteInline(state, 1, tag, color);
				}
				return true;
			case Vector2Tag:
				Vector2 vector = ReadInline<Vector2>(ptr);
				if (!write) state.PushNumber(vector[axis]);
				else
				{
					vector[axis] = number;
					WriteInline(state, 1, tag, vector);
				}
				return true;
			case QuaternionTag:
				Quaternion rotation = ReadInline<Quaternion>(ptr);
				if (!write) state.PushNumber(rotation[axis]);
				else
				{
					rotation[axis] = number;
					WriteInline(state, 1, tag, rotation);
				}
				return true;
			default:
				return false;
		}
	}

	// Handle only exact operand pairs. Mixed types, nil, and custom operators continue
	// through overload resolution so that their existing error and conversion rules apply.
	internal bool TryInlineBinary(LuaState state, int tag, ScriptObjectMetamethod op)
	{
		if (state.GetTop() != 2) return false;
		IntPtr first = state.ToUserDataTagged(1, tag);
		if (first == IntPtr.Zero) return false;
		switch (tag)
		{
			case ColorTag:
				{
					Color a = ReadInline<Color>(first);
					if (op == ScriptObjectMetamethod.Mul && state.IsNumber(2))
					{
						PushValueToLua(state, PTColor.ScaleRgb(a, (float)state.ToNumber(2)));
						return true;
					}
					IntPtr second = state.ToUserDataTagged(2, tag);
					if (second == IntPtr.Zero) return false;
					Color b = ReadInline<Color>(second);
					if (op == ScriptObjectMetamethod.Add) PushValueToLua(state, a + b);
					else if (op == ScriptObjectMetamethod.Sub) PushValueToLua(state, a - b);
					else if (op == ScriptObjectMetamethod.Eq) state.PushBoolean(a == b);
					else return false;
					return true;
				}
			case Vector2Tag:
				{
					Vector2 a = ReadInline<Vector2>(first);
					if (state.IsNumber(2))
					{
						float scalar = (float)state.ToNumber(2);
						if (op == ScriptObjectMetamethod.Mul) PushValueToLua(state, a * scalar);
						else if (op == ScriptObjectMetamethod.Div) PushValueToLua(state, a / scalar);
						else return false;
						return true;
					}
					IntPtr second = state.ToUserDataTagged(2, tag);
					if (second == IntPtr.Zero) return false;
					Vector2 b = ReadInline<Vector2>(second);
					if (op == ScriptObjectMetamethod.Add) PushValueToLua(state, a + b);
					else if (op == ScriptObjectMetamethod.Sub) PushValueToLua(state, a - b);
					else if (op == ScriptObjectMetamethod.Mul) PushValueToLua(state, a * b);
					else if (op == ScriptObjectMetamethod.Eq) state.PushBoolean(a == b);
					else return false;
					return true;
				}
			case QuaternionTag:
				{
					Quaternion a = ReadInline<Quaternion>(first);
					IntPtr second = state.ToUserDataTagged(2, tag);
					if (second == IntPtr.Zero) return false;
					Quaternion b = ReadInline<Quaternion>(second);
					if (op == ScriptObjectMetamethod.Add) PushValueToLua(state, a + b);
					else if (op == ScriptObjectMetamethod.Sub) PushValueToLua(state, a - b);
					else if (op == ScriptObjectMetamethod.Mul) PushValueToLua(state, a.Normalized() * b.Normalized());
					else if (op == ScriptObjectMetamethod.Eq) state.PushBoolean(a == b);
					else return false;
					return true;
				}
			default:
				return false;
		}
	}
}
