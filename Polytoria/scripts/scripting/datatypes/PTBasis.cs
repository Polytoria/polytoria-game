// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Utils;

namespace Polytoria.Scripting.Datatypes;

public class PTBasis : IScriptGDObject
{
	internal Basis basis;

	[ScriptProperty] public PTVector3 X { get => PTVector3.FromGDClass(basis.X); set => basis.X = value.vector; }
	[ScriptProperty] public PTVector3 Y { get => PTVector3.FromGDClass(basis.Y); set => basis.Y = value.vector; }
	[ScriptProperty] public PTVector3 Z { get => PTVector3.FromGDClass(basis.Z); set => basis.Z = value.vector; }
	[ScriptProperty] public PTBasis Orthonormalized => FromGDClass(basis.Orthonormalized());
	[ScriptProperty] public PTVector3 Scale => PTVector3.FromGDClass(basis.Scale);

	[ScriptProperty] public float Determinant => basis.Determinant();
	[ScriptProperty] public PTBasis Transposed => FromGDClass(basis.Transposed());

	[ScriptProperty] public PTVector3 Forward => PTVector3.FromGDClass(-basis.Z);
	[ScriptProperty] public PTVector3 Back => Z;
	[ScriptProperty] public PTVector3 Left => PTVector3.FromGDClass(-basis.X);
	[ScriptProperty] public PTVector3 Right => X;
	[ScriptProperty] public PTVector3 Up => Y;
	[ScriptProperty] public PTVector3 Down => PTVector3.FromGDClass(-basis.Y);

	[ScriptProperty] public static PTBasis Identity => new() { X = PTVector3.Right, Y = PTVector3.Up, Z = PTVector3.Back };

	public static PTBasis FromGDClass(Basis b) => new() { basis = b };

	public object ToGDClass() => basis;

	[ScriptMethod]
	public static PTBasis New() => Identity;

	[ScriptMethod(ConvertParamsToGD = false)]
	public static PTBasis New(PTVector3 x, PTVector3 y, PTVector3 z)
		=> new()
		{
			X = x,
			Y = y,
			Z = z,
		};

	[ScriptMethod(ConvertParamsToGD = false)]
	public static PTBasis New(PTQuaternion q) => FromGDClass(new(q.quat));

	[ScriptMethod]
	public static PTBasis New(
		float xx, float yx, float zx,
		float xy, float yy, float zy,
		float xz, float yz, float zz
	) => new() { basis = new(xx,yx,zx,xy,yy,zy,xz,yz,zz) };

	[ScriptMetamethod(ScriptObjectMetamethod.Add)]
	public static PTBasis Add(PTBasis a, PTBasis b)
		=> new()
		{
			X = PTVector3.FromGDClass(a.basis.X + b.basis.X),
			Y = PTVector3.FromGDClass(a.basis.Y + b.basis.Y),
			Z = PTVector3.FromGDClass(a.basis.Z + b.basis.Z),
		};

	[ScriptMetamethod(ScriptObjectMetamethod.Sub)]
	public static PTBasis Sub(PTBasis a, PTBasis b)
		=> new()
		{
			X = PTVector3.FromGDClass(a.basis.X - b.basis.X),
			Y = PTVector3.FromGDClass(a.basis.Y - b.basis.Y),
			Z = PTVector3.FromGDClass(a.basis.Z - b.basis.Z),
		};

	[ScriptMetamethod(ScriptObjectMetamethod.Mul)]
	public static PTBasis MulBasisBasis(PTBasis a, PTBasis b)
		=> FromGDClass(a.basis * b.basis);

	[ScriptMetamethod(ScriptObjectMetamethod.Mul)]
	public static PTVector3 MulBasisVector(PTBasis a, PTVector3 v)
		=> PTVector3.FromGDClass(a.basis * v.vector);

	[ScriptMetamethod(ScriptObjectMetamethod.Mul)]
	public static PTVector3 MulVectorBasis(PTVector3 v, PTBasis q)
		=> PTVector3.FromGDClass(q.basis * v.vector);

	[ScriptMetamethod(ScriptObjectMetamethod.Mul)]
	public static PTBasis MulBasisScalar(PTBasis b, double s)
		=> new()
		{
			X = PTVector3.FromGDClass(b.basis.X * (float)s),
			Y = PTVector3.FromGDClass(b.basis.Y * (float)s),
			Z = PTVector3.FromGDClass(b.basis.Z * (float)s),
		};

	[ScriptMetamethod(ScriptObjectMetamethod.Mul)]
	public static PTBasis MulScalarBasis(double s, PTBasis b)
		=> new()
		{
			X = PTVector3.FromGDClass(b.basis.X * (float)s),
			Y = PTVector3.FromGDClass(b.basis.Y * (float)s),
			Z = PTVector3.FromGDClass(b.basis.Z * (float)s),
		};

	[ScriptMetamethod(ScriptObjectMetamethod.Div)]
	public static PTBasis DivBasisScalar(PTBasis b, double s)
		=> new()
		{
			X = PTVector3.FromGDClass(b.basis.X / (float)s),
			Y = PTVector3.FromGDClass(b.basis.Y / (float)s),
			Z = PTVector3.FromGDClass(b.basis.Z / (float)s),
		};

	[ScriptMetamethod(ScriptObjectMetamethod.Div)]
	public static PTBasis DivScalarBasis(double s, PTBasis b)
		=> new()
		{
			X = PTVector3.FromGDClass(b.basis.X / (float)s),
			Y = PTVector3.FromGDClass(b.basis.Y / (float)s),
			Z = PTVector3.FromGDClass(b.basis.Z / (float)s),
		};

	[ScriptMetamethod(ScriptObjectMetamethod.Unm)]
	public static PTBasis Unm(PTBasis b)
		=> new()
		{
			X = PTVector3.FromGDClass(-b.basis.X),
			Y = PTVector3.FromGDClass(-b.basis.Y),
			Z = PTVector3.FromGDClass(-b.basis.Z),
		};

	[ScriptMetamethod(ScriptObjectMetamethod.Eq)]
	public static bool Eq(PTBasis a, PTBasis b)
		=> a.basis == b.basis;

	[ScriptMetamethod(ScriptObjectMetamethod.ToString)]
	public static string ToString(PTBasis? v)
	{
		if (v == null) return "<Basis>";
		return $"<Basis:({v.basis.X}, {v.basis.Y}, {v.basis.Z})>";
	}

	[ScriptMethod]
	public static PTBasis AngleAxis(float angle, Vector3 axis)
		=> FromGDClass(new Basis(axis, angle));

	[ScriptMethod(ConvertParamsToGD = false, SemiStatic = true)]
	public static PTBasis Inverse(PTBasis rotation)
		=> FromGDClass(rotation.basis.Inverse());

	[ScriptMethod(ConvertParamsToGD = false, SemiStatic = true)]
	public static PTBasis Lerp(PTBasis a, PTBasis b, float t)
		=> FromGDClass(new(){
			X = a.basis.X + t * (b.basis.X - a.basis.X),
			Y = a.basis.Y + t * (b.basis.Y - a.basis.Y),
			Z = a.basis.Z + t * (b.basis.Z - a.basis.Z),
		});

	[ScriptMethod(ConvertParamsToGD = false, SemiStatic = true)]
	public static PTQuaternion ToQuaternion(PTBasis b)
		=> PTQuaternion.FromGDClass(b.basis.GetRotationQuaternion());

	[ScriptMethod(ConvertParamsToGD = false, SemiStatic = true)]
	public static Vector3 ToEuler(PTBasis euler)
		=> MathUtils.Vector3RadToDeg(euler.basis.GetEuler());

	[ScriptMethod(ConvertParamsToGD = false, SemiStatic = true)]
	public static PTBasis Orthonormalize(PTBasis b)
		=> FromGDClass(b.basis.Orthonormalized());

	[ScriptMethod(ConvertParamsToGD = false, SemiStatic = true)]
	public static PTBasis Transpose(PTBasis b)
		=> FromGDClass(b.basis.Transposed());

	[ScriptMethod(ConvertParamsToGD = false, SemiStatic = true)]
	public static PTBasis Slerp(PTBasis a, PTBasis b, float t)
		=> FromGDClass(a.basis.Slerp(b.basis, t));

	[ScriptMethod(ConvertParamsToGD = false, SemiStatic = true)]
	public static PTBasis Rotated(PTBasis val, PTVector3 axis, float angle)
		=> FromGDClass(val.basis.Rotated(axis.vector, angle));

	[ScriptMethod(ConvertParamsToGD = false, SemiStatic = true)]
	public static PTBasis Scaled(PTBasis val, PTVector3 scale)
		=> FromGDClass(val.basis.Scaled(scale.vector));

	[ScriptMethod(ConvertParamsToGD = false, SemiStatic = true)]
	public static PTBasis ScaledLocal(PTBasis val, PTVector3 scale)
		=> FromGDClass(val.basis.ScaledLocal(scale.vector));

}
