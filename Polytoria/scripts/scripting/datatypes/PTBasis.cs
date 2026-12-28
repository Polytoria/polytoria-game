// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Utils;

namespace Polytoria.Scripting.Datatypes;

public class PTBasis3 : IScriptGDObject
{
	internal Basis basis;

	[ScriptProperty] public PTVector3 X { get => PTVector3.FromGDClass(basis.X); set => basis.X = value.vector; }
	[ScriptProperty] public PTVector3 Y { get => PTVector3.FromGDClass(basis.Y); set => basis.Y = value.vector; }
	[ScriptProperty] public PTVector3 Z { get => PTVector3.FromGDClass(basis.Z); set => basis.Z = value.vector; }
	[ScriptProperty] public PTBasis3 Orthonormalized => FromGDClass(basis.Orthonormalized());
	[ScriptProperty] public PTVector3 Scale => PTVector3.FromGDClass(basis.Scale);

	[ScriptProperty] public float Determinant => basis.Determinant();
	[ScriptProperty] public PTBasis3 Transposed => FromGDClass(basis.Transposed());

	[ScriptProperty] public PTVector3 Forward => PTVector3.FromGDClass(-basis.Z);
	[ScriptProperty] public PTVector3 Back => Z;
	[ScriptProperty] public PTVector3 Left => PTVector3.FromGDClass(-basis.X);
	[ScriptProperty] public PTVector3 Right => X;
	[ScriptProperty] public PTVector3 Up => Y;
	[ScriptProperty] public PTVector3 Down => PTVector3.FromGDClass(-basis.Y);

	[ScriptProperty] public static PTBasis3 Identity => new() { X = PTVector3.Right, Y = PTVector3.Up, Z = PTVector3.Back };

	public static PTBasis3 FromGDClass(Basis b) => new() { basis = b };

	public object ToGDClass() => basis;

	[ScriptMethod]
	public static PTBasis3 New() => Identity;

	[ScriptMethod(ConvertParamsToGD = false)]
	public static PTBasis3 New(PTVector3 x, PTVector3 y, PTVector3 z)
		=> new()
		{
			X = x,
			Y = y,
			Z = z,
		};

	[ScriptMethod(ConvertParamsToGD = false)]
	public static PTBasis3 New(PTQuaternion q) => FromGDClass(new(q.quat));

	[ScriptMethod]
	public static PTBasis3 New(
		float xx, float yx, float zx,
		float xy, float yy, float zy,
		float xz, float yz, float zz
	) => new() { basis = new(xx,yx,zx,xy,yy,zy,xz,yz,zz) };

	[ScriptMetamethod(ScriptObjectMetamethod.Add)]
	public static PTBasis3 Add(PTBasis3 a, PTBasis3 b)
		=> new()
		{
			X = PTVector3.FromGDClass(a.basis.X + b.basis.X),
			Y = PTVector3.FromGDClass(a.basis.Y + b.basis.Y),
			Z = PTVector3.FromGDClass(a.basis.Z + b.basis.Z),
		};

	[ScriptMetamethod(ScriptObjectMetamethod.Sub)]
	public static PTBasis3 Sub(PTBasis3 a, PTBasis3 b)
		=> new()
		{
			X = PTVector3.FromGDClass(a.basis.X - b.basis.X),
			Y = PTVector3.FromGDClass(a.basis.Y - b.basis.Y),
			Z = PTVector3.FromGDClass(a.basis.Z - b.basis.Z),
		};

	[ScriptMetamethod(ScriptObjectMetamethod.Mul)]
	public static PTBasis3 MulBasisBasis(PTBasis3 a, PTBasis3 b)
		=> FromGDClass(a.basis * b.basis);

	[ScriptMetamethod(ScriptObjectMetamethod.Mul)]
	public static PTVector3 MulBasisVector(PTBasis3 a, PTVector3 v)
		=> PTVector3.FromGDClass(a.basis * v.vector);

	[ScriptMetamethod(ScriptObjectMetamethod.Mul)]
	public static PTVector3 MulVectorBasis(PTVector3 v, PTBasis3 q)
		=> PTVector3.FromGDClass(q.basis * v.vector);

	[ScriptMetamethod(ScriptObjectMetamethod.Mul)]
	public static PTBasis3 MulBasisScalar(PTBasis3 b, double s)
		=> new()
		{
			X = PTVector3.FromGDClass(b.basis.X * (float)s),
			Y = PTVector3.FromGDClass(b.basis.Y * (float)s),
			Z = PTVector3.FromGDClass(b.basis.Z * (float)s),
		};

	[ScriptMetamethod(ScriptObjectMetamethod.Mul)]
	public static PTBasis3 MulScalarBasis(double s, PTBasis3 b)
		=> new()
		{
			X = PTVector3.FromGDClass(b.basis.X * (float)s),
			Y = PTVector3.FromGDClass(b.basis.Y * (float)s),
			Z = PTVector3.FromGDClass(b.basis.Z * (float)s),
		};

	[ScriptMetamethod(ScriptObjectMetamethod.Div)]
	public static PTBasis3 DivBasisScalar(PTBasis3 b, double s)
		=> new()
		{
			X = PTVector3.FromGDClass(b.basis.X / (float)s),
			Y = PTVector3.FromGDClass(b.basis.Y / (float)s),
			Z = PTVector3.FromGDClass(b.basis.Z / (float)s),
		};

	[ScriptMetamethod(ScriptObjectMetamethod.Div)]
	public static PTBasis3 DivScalarBasis(double s, PTBasis3 b)
		=> new()
		{
			X = PTVector3.FromGDClass(b.basis.X / (float)s),
			Y = PTVector3.FromGDClass(b.basis.Y / (float)s),
			Z = PTVector3.FromGDClass(b.basis.Z / (float)s),
		};

	[ScriptMetamethod(ScriptObjectMetamethod.Unm)]
	public static PTBasis3 Unm(PTBasis3 b)
		=> new()
		{
			X = PTVector3.FromGDClass(-b.basis.X),
			Y = PTVector3.FromGDClass(-b.basis.Y),
			Z = PTVector3.FromGDClass(-b.basis.Z),
		};

	[ScriptMetamethod(ScriptObjectMetamethod.Eq)]
	public static bool Eq(PTBasis3 a, PTBasis3 b)
		=> a.basis == b.basis;

	[ScriptMetamethod(ScriptObjectMetamethod.ToString)]
	public static string ToString(PTBasis3? v)
	{
		if (v == null) return "<Basis3>";
		return $"<Basis3:(({v.basis.X.X}, {v.basis.X.Y}, {v.basis.X.Z}), ({v.basis.Y.X}, {v.basis.Y.Y}, {v.basis.Y.Z}), ({v.basis.Z.X}, {v.basis.Z.Y}, {v.basis.Z.Z}))>";
	}

	[ScriptMethod]
	public static PTBasis3 AngleAxis(float angle, Vector3 axis)
		=> FromGDClass(new Basis(axis, angle));

	[ScriptMethod(ConvertParamsToGD = false, SemiStatic = true)]
	public static PTBasis3 Inverse(PTBasis3 rotation)
		=> FromGDClass(rotation.basis.Inverse());

	[ScriptMethod(ConvertParamsToGD = false, SemiStatic = true)]
	public static PTBasis3 Lerp(PTBasis3 a, PTBasis3 b, float t)
		=> FromGDClass(new(){
			X = a.basis.X + t * (b.basis.X - a.basis.X),
			Y = a.basis.Y + t * (b.basis.Y - a.basis.Y),
			Z = a.basis.Z + t * (b.basis.Z - a.basis.Z),
		});

	[ScriptMethod(ConvertParamsToGD = false, SemiStatic = true)]
	public static Vector3 ToEuler(PTBasis3 euler)
		=> MathUtils.Vector3RadToDeg(euler.basis.GetEuler());

	[ScriptMethod(ConvertParamsToGD = false, SemiStatic = true)]
	public static PTBasis3 Orthonormalize(PTBasis3 b)
		=> FromGDClass(b.basis.Orthonormalized());

	[ScriptMethod(ConvertParamsToGD = false, SemiStatic = true)]
	public static PTBasis3 Transpose(PTBasis3 b)
		=> FromGDClass(b.basis.Transposed());

	[ScriptMethod(ConvertParamsToGD = false, SemiStatic = true)]
	public static PTBasis3 Slerp(PTBasis3 a, PTBasis3 b, float t)
		=> FromGDClass(a.basis.Slerp(b.basis, t));

	[ScriptMethod(ConvertParamsToGD = false, SemiStatic = true)]
	public static PTBasis3 Rotated(PTBasis3 val, PTVector3 axis, float angle)
		=> FromGDClass(val.basis.Rotated(axis.vector, angle));

	[ScriptMethod(ConvertParamsToGD = false, SemiStatic = true)]
	public static PTBasis3 Scaled(PTBasis3 val, PTVector3 scale)
		=> FromGDClass(val.basis.Scaled(scale.vector));

	[ScriptMethod(ConvertParamsToGD = false, SemiStatic = true)]
	public static PTBasis3 ScaledLocal(PTBasis3 val, PTVector3 scale)
		=> FromGDClass(val.basis.ScaledLocal(scale.vector));

}
