// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;

namespace Polytoria.Scripting.Datatypes;

public class PTBounds : IScriptGDObject
{
	internal Aabb aabb;

	[ScriptProperty] public Vector3 Center => aabb.GetCenter();
	[ScriptProperty] public Vector3 Size { get => aabb.Size; set => aabb.Size = value; }
	[ScriptProperty] public Vector3 Extents => aabb.Size / 2;
	[ScriptProperty, ScriptLegacyProperty("Min")] public Vector3 Start => aabb.Position;
	[ScriptProperty, ScriptLegacyProperty("Max")] public Vector3 End { get => aabb.End; set => aabb.End = value; }
	[ScriptProperty] public float Volume => aabb.Volume;

	public static PTBounds FromGDClass(Aabb bound)
	{
		return new PTBounds()
		{
			aabb = bound
		};
	}

	public object ToGDClass()
	{
		return aabb;
	}

	[ScriptMethod]
	public static PTBounds New()
	{
		return FromGDClass(new());
	}

	[ScriptMethod]
	public static PTBounds New(Vector3 position, Vector3 size)
	{
		return FromGDClass(new(position, size));
	}

	[ScriptMetamethod(ScriptObjectMetamethod.Add)]
	public static PTBounds AddBoundsVector(PTBounds bounds, PTVector3 offset)
		=> FromGDClass(new(bounds.Start + offset.vector, bounds.Size));

	[ScriptMetamethod(ScriptObjectMetamethod.Add)]
	public static PTBounds AddVectorBounds(PTVector3 offset, PTBounds bounds)
		=> FromGDClass(new(bounds.Start + offset.vector, bounds.Size));

	[ScriptMetamethod(ScriptObjectMetamethod.Add)]
	public static PTBounds AddBoundsBounds(PTBounds a, PTBounds b)
		=> FromGDClass(a.aabb.Merge(b.aabb));

	[ScriptMetamethod(ScriptObjectMetamethod.Sub)]
	public static PTBounds SubBoundsVector(PTBounds bounds, PTVector3 offset)
		=> FromGDClass(new(bounds.Start - offset.vector, bounds.Size));

	[ScriptMetamethod(ScriptObjectMetamethod.Sub)]
	public static PTBounds SubVectorBounds(PTVector3 offset, PTBounds bounds)
		=> FromGDClass(new(offset.vector - bounds.Start - bounds.Size, bounds.Size));

	[ScriptMetamethod(ScriptObjectMetamethod.Unm)]
	public static PTBounds Unm(PTBounds b)
		=> FromGDClass(new(-b.Start - b.Size, b.Size));

	[ScriptMetamethod(ScriptObjectMetamethod.Mul)]
	public static PTBounds MulBoundsBounds(PTBounds a, PTBounds b)
		=> FromGDClass(a.aabb.Intersection(b.aabb));

	[ScriptMetamethod(ScriptObjectMetamethod.Mul)]
	public static PTBounds MulBoundsScalar(PTBounds b, float s)
		=> s < 0 ?
			FromGDClass(new((b.Start - b.Size) * -s, b.Size * -s)) :
			FromGDClass(new(b.Start * s, b.Size * s));

	[ScriptMetamethod(ScriptObjectMetamethod.Mul)]
	public static PTBounds MulScalarBounds(float s, PTBounds b)
		=> s < 0 ?
			FromGDClass(new((-b.Start - b.Size) * -s, b.Size * -s)) :
			FromGDClass(new(b.Start * s, b.Size * s));

	[ScriptMetamethod(ScriptObjectMetamethod.Div)]
	public static PTBounds DivBoundsScalar(PTBounds b, float s)
		=> s < 0 ?
			FromGDClass(new((-b.Start - b.Size) / -s, b.Size / -s)) :
			FromGDClass(new(b.Start / s, b.Size / s));


	[ScriptMetamethod(ScriptObjectMetamethod.Index)]
	public static bool Index(PTBounds g, PTVector3 l) => g.aabb.HasPoint(l.vector);

	[ScriptMetamethod(ScriptObjectMetamethod.Eq)]
	public static bool Eq(PTBounds a, PTBounds b) => a.aabb == b.aabb;

	[ScriptMetamethod(ScriptObjectMetamethod.Lt)]
	public static bool LtBoundsBounds(PTBounds l, PTBounds g) => g.aabb.Encloses(l.aabb);

	[ScriptMetamethod(ScriptObjectMetamethod.Lt)]
	public static bool LtVectorBounds(PTVector3 l, PTBounds g) => g.aabb.HasPoint(l.vector);

	[ScriptMetamethod(ScriptObjectMetamethod.Le)]
	public static bool LeBoundsBounds(PTBounds l, PTBounds g) => g.aabb.Encloses(l.aabb);

	[ScriptMetamethod(ScriptObjectMetamethod.Le)]
	public static bool LeVectorBounds(PTVector3 l, PTBounds g) => g.aabb.HasPoint(l.vector);

	[ScriptMetamethod(ScriptObjectMetamethod.ToString)]
	public static string ToString(PTBounds? v)
	{
		if (v == null) return "<Bounds>";
		return $"<Bounds:({v.Start}, {v.End}, {v.Size})>";
	}

	[ScriptMethod(ConvertParamsToGD = false, SemiStatic = true)] public static Vector3 ClosestPoint(PTBounds bounds, PTVector3 point) => point.vector.Clamp(bounds.aabb.Position, bounds.aabb.End);
	[ScriptMethod(ConvertParamsToGD = false, SemiStatic = true)] public static bool Contains(PTBounds bounds, PTVector3 point) => bounds.aabb.HasPoint(point.vector);
	[ScriptMethod(ConvertParamsToGD = false, SemiStatic = true)] public static PTBounds Encapsulate(PTBounds bounds, PTVector3 point) => FromGDClass(bounds.aabb.Expand(point.vector));
	[ScriptMethod(ConvertParamsToGD = false, SemiStatic = true)] public static PTBounds Expand(PTBounds bounds, float amount) => FromGDClass(bounds.aabb.Grow(amount));
	[ScriptMethod(ConvertParamsToGD = false, SemiStatic = true)] public static bool Intersects(PTBounds bounds, PTBounds other) => bounds.aabb.Intersects(other.aabb);
	[ScriptMethod(ConvertParamsToGD = false, SemiStatic = true)] public static PTBounds Intersection(PTBounds bounds, PTBounds other) => FromGDClass(bounds.aabb.Intersection(other.aabb));

	[ScriptMethod(ConvertParamsToGD = false, SemiStatic = true)]
	public static PTBounds SetMinMax(PTBounds bounds, PTVector3 min, PTVector3 max)
	{
		Aabb aabb = bounds.aabb;
		aabb.Position = min.vector;
		aabb.Size = max.vector - min.vector;
		return FromGDClass(aabb);
	}

	[ScriptMethod(ConvertParamsToGD = false, SemiStatic = true)] public static float Distance(PTBounds bounds, PTVector3 point) => point.vector.DistanceTo(ClosestPoint(bounds, point));
	[ScriptMethod(ConvertParamsToGD = false, SemiStatic = true)] public static float SqrDistance(PTBounds bounds, PTVector3 point) => point.vector.DistanceSquaredTo(ClosestPoint(bounds, point));
}
