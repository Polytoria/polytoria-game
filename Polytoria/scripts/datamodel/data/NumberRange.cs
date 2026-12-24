// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Datamodel.Interfaces;
using Polytoria.Scripting;
using System;

namespace Polytoria.Datamodel.Data;

public struct NumberRange(float min, float max) : IScriptObject, IData
{
	[ScriptProperty]
	public float Min
	{
		get;
		set
		{
			field = value;
			if (field > Max)
			{
				Max = field;
			}
		}
	} = min;

	[ScriptProperty]
	public float Max
	{
		get;
		set
		{
			field = value;
			if (field < Min)
			{
				Min = field;
			}
		}
	} = max;

	[ScriptMethod]
	public static NumberRange New(float from, float to)
	{
		return new(from, to);
	}

	[ScriptMethod]
	public readonly float Lerp(float t)
	{
		return Mathf.Lerp(Min, Max, t);
	}

	public override readonly int GetHashCode()
	{
		return HashCode.Combine(Min, Max);
	}

	public object Clone()
	{
		return new NumberRange(Min, Max);
	}
}
