// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Datamodel.Interfaces;
using Polytoria.Scripting;
using System;

namespace Polytoria.Datamodel.Data;

public struct NumberRange : IScriptObject, IData
{
	private float _min = 0;
	private float _max = 0;

	[ScriptProperty]
	public float Min
	{
		readonly get => _min;
		set
		{
			_min = value;
			if (_min > _max)
			{
				_max = _min;
			}
		}
	}

	[ScriptProperty]
	public float Max
	{
		readonly get => _max;
		set
		{
			_max = value;
			if (_max < _min)
			{
				_min = _max;
			}
		}
	}

	public NumberRange() { }

	public NumberRange(float min, float max)
	{
		_min = min;
		_max = max;
	}

	[ScriptMethod]
	public static NumberRange New(float from, float to)
	{
		return new() { Min = from, Max = to };
	}

	[ScriptProperty] public static NumberRange Zero { get; private set; } = new(0, 0);
	[ScriptProperty] public static NumberRange Invalid { get; private set; } = new(Single.NaN, Single.NaN);

	[ScriptMethod]
	public readonly float Lerp(float t) => Mathf.Lerp(Min, Max, t);

	/// <summary>
	/// Returns a uniformly random number which is a member of the range. Inclusive.
	/// </summary>
	[ScriptMethod]
	public readonly float Random() => Mathf.Lerp(Min, Max, GD.Randf());

	/// <summary>
	/// Returns whether a number is a member of the range. Inclusive.
	/// </summary>
	[ScriptMethod]
	public readonly bool Contains(float s) => s >= Min && s <= Max;

	public override readonly int GetHashCode()
	{
		return HashCode.Combine(Min, Max);
	}

	public object Clone()
	{
		return new NumberRange() { Min = Min, Max = Max };
	}

	/// <summary>
	/// Returns the intersection of the given ranges. Returns NumberRange.Invalid if the intersection is empty.
	/// </summary>
	[ScriptMethod(SemiStatic = true)]
	public static NumberRange Intersect(NumberRange a, NumberRange b)
	{
		float min = MathF.Max(a.Min, b.Min);
		float max = MathF.Min(a.Max, b.Max);
		if (min > max) return Invalid;
		return new(min, max);
	}

	/// <summary>
	/// Returns the smallest contiguous number range containing the given ranges.
	/// </summary>
	[ScriptMethod(SemiStatic = true)]
	public static NumberRange Merge(NumberRange a, NumberRange b)
	{
		return new(MathF.Min(a.Min, b.Min), MathF.Max(a.Max, b.Max));
	}

	[ScriptMetamethod(ScriptObjectMetamethod.Add)]
	public static NumberRange AddRangeScalar(NumberRange range, double s)
		=> new(range.Min + (float)s, range.Max + (float)s);

	[ScriptMetamethod(ScriptObjectMetamethod.Add)]
	public static NumberRange AddScalarRange(double s, NumberRange range)
		=> new(range.Min + (float)s, range.Max + (float)s);

	[ScriptMetamethod(ScriptObjectMetamethod.Add)]
	public static NumberRange AddRangeRange(NumberRange a, NumberRange b) => Merge(a, b);

	[ScriptMetamethod(ScriptObjectMetamethod.Sub)]
	public static NumberRange SubRangeScalar(NumberRange range, double s)
		=> new(range.Min - (float)s, range.Max - (float)s);

	[ScriptMetamethod(ScriptObjectMetamethod.Sub)]
	public static NumberRange SubScalarRange(double s, NumberRange range)
		=> new(range.Min - (float)s, range.Max - (float)s);

	[ScriptMetamethod(ScriptObjectMetamethod.Unm)]
	public static NumberRange Unm(NumberRange range)
		=> new(-range.Max, -range.Min);

	[ScriptMetamethod(ScriptObjectMetamethod.Mul)]
	public static NumberRange MulRangeRange(NumberRange a, NumberRange b) => Intersect(a, b);

	[ScriptMetamethod(ScriptObjectMetamethod.Mul)]
	public static NumberRange MulScalarRange(NumberRange range, double s)
		=> s < 0 ? new(range.Max * (float)s, range.Min * (float)s) : new(range.Min * (float)s, range.Max * (float)s);

	[ScriptMetamethod(ScriptObjectMetamethod.Mul)]
	public static NumberRange MulScalarRange(double s, NumberRange range)
		=> s < 0 ? new(range.Max * (float)s, range.Min * (float)s) : new(range.Min * (float)s, range.Max * (float)s);

	[ScriptMetamethod(ScriptObjectMetamethod.Div)]
	public static NumberRange DivScalarRange(NumberRange range, double s)
		=> s < 0 ? new(range.Max / (float)s, range.Min / (float)s) : new(range.Min / (float)s, range.Max / (float)s);


	[ScriptMetamethod(ScriptObjectMetamethod.Eq)]
	public static bool Eq(NumberRange a, NumberRange b) => a.Min == b.Min && a.Max == b.Max;

	[ScriptMetamethod(ScriptObjectMetamethod.ToString)]
	public static string ToString(NumberRange v)
	{
		return $"<NumberRange:[{v.Min}, {v.Max}]>";
	}
}
