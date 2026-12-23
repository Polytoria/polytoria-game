// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using System;

namespace Polytoria.Scripting.Luau;

/// <summary>
/// Moves the value of a script property between its object and the Lua stack
/// </summary>
internal abstract class ScriptPropertyAccessor
{
	public abstract bool CanSet { get; }

	public abstract void Push(LuauProvider provider, LuaState state, object target);

	/// <summary>
	/// Assign the Lua value at the index if it already has the type of the property.
	/// Any other value has to be converted first and is assigned with <see cref="Set"/>.
	/// </summary>
	/// <returns>False if nothing was assigned</returns>
	public abstract bool TrySet(LuaState state, int index, object target);

	public abstract void Set(object target, object? value);
}

internal abstract class ScriptPropertyAccessor<T>(Func<object, T> getter, Action<object, T>? setter) : ScriptPropertyAccessor
{
	public sealed override bool CanSet => setter != null;

	public sealed override void Push(LuauProvider provider, LuaState state, object target)
	{
		PushValue(provider, state, getter(target));
	}

	public sealed override bool TrySet(LuaState state, int index, object target)
	{
		if (setter == null || !TryRead(state, index, out T value))
			return false;

		setter(target, value);
		return true;
	}

	public sealed override void Set(object target, object? value) => setter!(target, (T)value!);

	protected abstract void PushValue(LuauProvider provider, LuaState state, T value);

	protected abstract bool TryRead(LuaState state, int index, out T value);
}

internal sealed class ObjectPropertyAccessor(Func<object, object?> getter, Action<object, object?>? setter) : ScriptPropertyAccessor<object?>(getter, setter)
{
	protected override void PushValue(LuauProvider provider, LuaState state, object? value) => provider.PushValueToLua(state, value);

	protected override bool TryRead(LuaState state, int index, out object? value)
	{
		value = null;
		return false;
	}
}

internal sealed class BooleanPropertyAccessor(Func<object, bool> getter, Action<object, bool>? setter) : ScriptPropertyAccessor<bool>(getter, setter)
{
	protected override void PushValue(LuauProvider provider, LuaState state, bool value) => state.PushBoolean(value);

	protected override bool TryRead(LuaState state, int index, out bool value)
	{
		value = state.ToBoolean(index);
		return state.IsBoolean(index);
	}
}

internal sealed class SinglePropertyAccessor(Func<object, float> getter, Action<object, float>? setter) : ScriptPropertyAccessor<float>(getter, setter)
{
	protected override void PushValue(LuauProvider provider, LuaState state, float value) => state.PushNumber(value);

	protected override bool TryRead(LuaState state, int index, out float value)
	{
		value = (float)state.ToNumber(index);
		return state.IsNumber(index);
	}
}

internal sealed class DoublePropertyAccessor(Func<object, double> getter, Action<object, double>? setter) : ScriptPropertyAccessor<double>(getter, setter)
{
	protected override void PushValue(LuauProvider provider, LuaState state, double value) => state.PushNumber(value);

	protected override bool TryRead(LuaState state, int index, out double value)
	{
		value = state.ToNumber(index);
		return state.IsNumber(index);
	}
}

internal sealed class Int32PropertyAccessor(Func<object, int> getter, Action<object, int>? setter) : ScriptPropertyAccessor<int>(getter, setter)
{
	protected override void PushValue(LuauProvider provider, LuaState state, int value) => state.PushNumber(value);

	protected override bool TryRead(LuaState state, int index, out int value)
	{
		value = (int)state.ToNumber(index);
		return state.IsNumber(index);
	}
}

internal sealed class StringPropertyAccessor(Func<object, string?> getter, Action<object, string?>? setter) : ScriptPropertyAccessor<string?>(getter, setter)
{
	protected override void PushValue(LuauProvider provider, LuaState state, string? value)
	{
		if (value != null)
			state.PushString(value);
		else
			state.PushNil();
	}

	protected override bool TryRead(LuaState state, int index, out string? value)
	{
		// ToString would turn a number on the stack into a string
		value = state.IsString(index) ? state.ToString(index) : null;
		return value != null;
	}
}

internal sealed class Vector2PropertyAccessor(Func<object, Vector2> getter, Action<object, Vector2>? setter) : ScriptPropertyAccessor<Vector2>(getter, setter)
{
	protected override void PushValue(LuauProvider provider, LuaState state, Vector2 value) => provider.PushVector2(state, value);

	protected override bool TryRead(LuaState state, int index, out Vector2 value) => LuauProvider.TryReadVector2(state, index, out value);
}

internal sealed class Vector3PropertyAccessor(Func<object, Vector3> getter, Action<object, Vector3>? setter) : ScriptPropertyAccessor<Vector3>(getter, setter)
{
	protected override void PushValue(LuauProvider provider, LuaState state, Vector3 value) => state.PushVector(value);

	protected override bool TryRead(LuaState state, int index, out Vector3 value)
	{
		value = state.ToVector(index);
		return state.Type(index) == LuaType.Vector;
	}
}

internal sealed class ColorPropertyAccessor(Func<object, Color> getter, Action<object, Color>? setter) : ScriptPropertyAccessor<Color>(getter, setter)
{
	protected override void PushValue(LuauProvider provider, LuaState state, Color value) => provider.PushColor(state, value);

	protected override bool TryRead(LuaState state, int index, out Color value) => LuauProvider.TryReadColor(state, index, out value);
}

internal sealed class QuaternionPropertyAccessor(Func<object, Quaternion> getter, Action<object, Quaternion>? setter) : ScriptPropertyAccessor<Quaternion>(getter, setter)
{
	protected override void PushValue(LuauProvider provider, LuaState state, Quaternion value) => provider.PushQuaternion(state, value);

	protected override bool TryRead(LuaState state, int index, out Quaternion value) => LuauProvider.TryReadQuaternion(state, index, out value);
}
