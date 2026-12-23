// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Attributes;
using Polytoria.Datamodel;
using Polytoria.Datamodel.Services;
using Polytoria.Scripting;
using Polytoria.Scripting.Datatypes;
using Polytoria.Scripting.Luau;
using Polytoria.Shared;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Polytoria.Tests;

// Member lookups share static caches that aren't thread safe
[CollectionDefinition(nameof(LuauAccessTest), DisableParallelization = true)]
[Collection(nameof(LuauAccessTest))]
public class LuauAccessTest
{
	private const BindingFlags MemberFlags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy;

	public LuauAccessTest()
	{
		Globals.UseNodes = false;
	}

	private static IEnumerable<Type> ScriptTypes()
	{
		return typeof(IScriptObject).Assembly.GetTypes().Where(t => t.IsAssignableTo(typeof(IScriptObject)) && !t.IsInterface && !t.ContainsGenericParameters);
	}

	private static LuaMetatable.OverloadSet OverloadsOf(string name)
	{
		return new([.. typeof(LuauAccessTest).GetMethods(BindingFlags.NonPublic | BindingFlags.Static).Where(m => m.Name == name)]);
	}

	private static void TakeVectors(PTVector2[] vectors) { }
	private static void TakeMap(Dictionary<string, string> map) { }
	private static void TakeNumber(float number) { }
	private static void TakeEither(float number) { }
	private static void TakeEither(PTVector2 vector) { }
	private static void TakeNumberOrText(double number) { }
	private static void TakeNumberOrText(string text) { }
	private static void TakeOptional(int required, [ScriptingCaller] Script caller, float number = 5, string? text = "a", int? count = null) { }
	private static void TakeParams(string name, params object?[] rest) { }

	[Fact]
	public void Resolve_InvalidTable_DoesNotAffectValidTable()
	{
		LuaMetatable.OverloadSet overloads = OverloadsOf(nameof(TakeVectors));

		Assert.Null(overloads.Resolve([new object?[] { "x" }]));
		Assert.NotNull(overloads.Resolve([new object?[] { PTVector2.One }]));
		Assert.Null(overloads.Resolve([new object?[] { "x" }]));

		Assert.Null(overloads.Resolve([new Dictionary<object, object?> { ["a"] = 1.0 }]));
		Assert.NotNull(overloads.Resolve([new Dictionary<object, object?>()]));

		overloads = OverloadsOf(nameof(TakeMap));
		Assert.Null(overloads.Resolve([new Dictionary<object, object?> { ["a"] = PTVector2.One }]));
		Assert.NotNull(overloads.Resolve([new Dictionary<object, object?> { ["a"] = "b" }]));
	}

	[Fact]
	public void Resolve_Map_AcceptsConvertibleEntries()
	{
		Dictionary<object, object?> map = new() { ["a"] = "b", ["count"] = 5.0, [1] = true };

		Assert.NotNull(OverloadsOf(nameof(TakeMap)).Resolve([map]));
		Assert.Equal(new Dictionary<string, string> { ["a"] = "b", ["count"] = "5", ["1"] = "True" }, ScriptService.ConvertToPropertyType(map, typeof(Dictionary<string, string>)));
	}

	[Fact]
	public void Resolve_NumericString_IsCheckedOnEveryCall()
	{
		LuaMetatable.OverloadSet overloads = OverloadsOf(nameof(TakeNumber));

		Assert.Null(overloads.Resolve(["abc"]));
		Assert.NotNull(overloads.Resolve(["5"]));
		Assert.Null(overloads.Resolve(["abc"]));
	}

	[Fact]
	public void Resolve_NumericString_KeepsFirstOverloadThatAcceptsIt()
	{
		LuaMetatable.OverloadSet overloads = OverloadsOf(nameof(TakeNumberOrText));

		Assert.Equal([typeof(string)], overloads.Resolve(["abc"])?.ParameterTypes);
		Assert.Equal([typeof(string)], overloads.Resolve(["5"])?.ParameterTypes);

		overloads = OverloadsOf(nameof(TakeNumberOrText));
		Assert.Equal([typeof(double)], overloads.Resolve(["5"])?.ParameterTypes);
		Assert.Equal([typeof(string)], overloads.Resolve(["abc"])?.ParameterTypes);
		Assert.Equal([typeof(double)], overloads.Resolve(["6"])?.ParameterTypes);
	}

	[Fact]
	public void Resolve_PicksOverloadByType()
	{
		LuaMetatable.OverloadSet overloads = OverloadsOf(nameof(TakeEither));

		for (int i = 0; i < 2; i++)
		{
			Assert.Equal([typeof(float)], overloads.Resolve([1.0])?.ParameterTypes);
			Assert.Equal([typeof(PTVector2)], overloads.Resolve([PTVector2.One])?.ParameterTypes);
			Assert.Null(overloads.Resolve([1.0, PTVector2.One]));
		}
	}

	[Fact]
	public void Resolve_OptionalParameters_CanBeOmitted()
	{
		LuaMetatable.OverloadSet overloads = OverloadsOf(nameof(TakeOptional));

		Assert.Null(overloads.Resolve([]));
		Assert.Null(overloads.Resolve([1.0, 1.0, "b", 2.0, 3.0]));
		Assert.NotNull(overloads.Resolve([1.0, 1.0, "b", 2.0]));

		LuaMetatable.MethodInvocationData? method = overloads.Resolve([1.0]);
		Assert.NotNull(method);
		Assert.Equal(1, method.CallerParamIndex);
		Assert.Equal([null, null, 5f, "a", null], method.DefaultValues);
	}

	[Fact]
	public void Resolve_ParamsMethod_TakesAnyNumberOfArguments()
	{
		LuaMetatable.OverloadSet overloads = OverloadsOf(nameof(TakeParams));

		Assert.Null(overloads.Resolve([]));
		Assert.True(overloads.Resolve(["a"])?.HasParams);
		Assert.True(overloads.Resolve(["a", 1.0, null, "b"])?.HasParams);
	}

	[Fact]
	public void IsObjectConvertible_Null()
	{
		Assert.True(ScriptService.IsObjectConvertible(null, typeof(object)));
		Assert.True(ScriptService.IsObjectConvertible(null, typeof(Instance)));
		Assert.True(ScriptService.IsObjectConvertible(null, typeof(int?)));
		Assert.False(ScriptService.IsObjectConvertible(null, typeof(int)));
	}

	[Fact]
	public void ConvertToPropertyType_ArrayWithHoles_SkipsThem()
	{
		Assert.Equal(new[] { "a", "b" }, ScriptService.ConvertToPropertyType(new object?[] { null, "a", null, "b" }, typeof(string[])));
		Assert.Throws<Exception>(() => ScriptService.ConvertToPropertyType(new object?[] { 1.0, null }, typeof(int[])));
	}

	[Theory]
	[InlineData(1.75)]
	[InlineData(-1.75)]
	[InlineData(double.NaN)]
	[InlineData(double.PositiveInfinity)]
	[InlineData(1e300)]
	public void ConvertToPropertyType_Number_MatchesCast(double number)
	{
		Assert.Equal((float)number, ScriptService.ConvertToPropertyType(number, typeof(float)));
		Assert.Equal((float)number, ScriptService.ConvertToPropertyType(number, typeof(float?)));
		Assert.Equal((int)number, ScriptService.ConvertToPropertyType(number, typeof(int)));
		Assert.Equal((long)number, ScriptService.ConvertToPropertyType(number, typeof(long)));
		Assert.Equal((uint)number, ScriptService.ConvertToPropertyType(number, typeof(uint)));
		Assert.Equal(number, ScriptService.ConvertToPropertyType(number, typeof(double)));
		Assert.Equal(number, ScriptService.ConvertToPropertyType(number, typeof(object)));
	}

	[Fact]
	public void MemberLookup_IsCaseSensitive()
	{
		Assert.Equal("Name", ScriptService.GetScriptPropertyOfName(typeof(Part), "Name")?.Name);
		Assert.Null(ScriptService.GetScriptPropertyOfName(typeof(Part), "name"));
		Assert.Null(ScriptService.GetScriptPropertyOfName(typeof(Part), "NoSuchMember"));

		Assert.Equal(4, ScriptService.ResolveMethods(typeof(PTColor), "New", false).Methods.Length);
		Assert.Empty(ScriptService.ResolveMethods(typeof(PTColor), "new", false).Methods);
		Assert.Empty(ScriptService.ResolveMethods(typeof(PTColor), "NoSuchMember", false).Methods);
	}

	[Fact]
	public void MemberLookup_Compatibility_PrefersLegacyNames()
	{
		Assert.Equal(nameof(NetworkedObject.LegacyClassName), ScriptService.GetScriptPropertyOfName(typeof(Part), "className", true)?.Name);
		Assert.Equal(nameof(PTBounds.Start), ScriptService.GetScriptPropertyOfName(typeof(PTBounds), "min", true)?.Name);
		Assert.Equal(nameof(PTBounds.Start), ScriptService.GetScriptPropertyOfName(typeof(PTBounds), "start", true)?.Name);
		Assert.Null(ScriptService.GetScriptPropertyOfName(typeof(PTBounds), "Min"));

		Assert.Equal([nameof(Instance.LegacyFindChild)], ScriptService.ResolveMethods(typeof(Part), "findchild", true).Methods.Select(m => m.Name));
		Assert.Equal([nameof(Instance.FindChild)], ScriptService.ResolveMethods(typeof(Part), "FindChild", false).Methods.Select(m => m.Name));
	}

	[Fact]
	public void ScriptMembers_HaveGeneratedCode()
	{
		HashSet<string> names = [.. ScriptInterfaceInvokers.MemberNames()];

		foreach (Type type in ScriptTypes())
		{
			foreach (PropertyInfo property in type.GetProperties(MemberFlags).Where(p => p.IsDefined(typeof(ScriptPropertyAttribute), false)))
			{
				ScriptPropertyAccessor? accessor = ScriptInterfaceInvokers.TryGetAccessor(property);
				Assert.True(accessor != null, $"{type.Name}.{property.Name}");
				Assert.True(accessor.CanSet || property.GetSetMethod() == null, $"{type.Name}.{property.Name}");
				Assert.Contains(property.Name, names);
			}

			foreach (MethodInfo method in type.GetMethods(MemberFlags).Where(m => m.IsDefined(typeof(ScriptMethodAttribute)) || m.IsDefined(typeof(ScriptMetamethodAttribute))))
			{
				Assert.True(ScriptInterfaceInvokers.TryGetInvoker(method) != null, $"{type.Name}.{method.Name}");
				Assert.Contains(method.Name, names);
			}
		}
	}

	[Fact]
	public void PropertyAccessor_AssignsOnlyValuesOfItsType()
	{
		using LuaState state = new();
		List<object?> assigned = [];
		ScriptPropertyAccessor[] accessors =
		[
			new BooleanPropertyAccessor(_ => false, (_, v) => assigned.Add(v)),
			new SinglePropertyAccessor(_ => 0, (_, v) => assigned.Add(v)),
			new Int32PropertyAccessor(_ => 0, (_, v) => assigned.Add(v)),
			new StringPropertyAccessor(_ => null, (_, v) => assigned.Add(v)),
			new Vector3PropertyAccessor(_ => default, (_, v) => assigned.Add(v)),
		];

		object?[] AssignTopOfStack()
		{
			assigned.Clear();
			foreach (ScriptPropertyAccessor accessor in accessors)
				accessor.TrySet(state, -1, this);
			return [.. assigned];
		}

		state.PushBoolean(true);
		Assert.Equal([true], AssignTopOfStack());
		state.PushNumber(-2.5);
		Assert.Equal([-2.5f, -2], AssignTopOfStack());
		state.PushString("5");
		Assert.Equal(["5"], AssignTopOfStack());
		state.PushVector(Godot.Vector3.One);
		Assert.Equal([Godot.Vector3.One], AssignTopOfStack());
		state.PushNil();
		Assert.Empty(AssignTopOfStack());
	}

	[Fact]
	public void GetMetamethods_FindsInheritedMetamethods()
	{
		foreach (Type type in ScriptTypes())
		{
			var expected = type.GetMethods(MemberFlags).Where(m => m.IsDefined(typeof(ScriptMetamethodAttribute))).Select(m => (m.DeclaringType, m.ToString()));
			var actual = ScriptService.GetMetamethods(type).Select(m => (m.Method.DeclaringType, m.Method.ToString()));
			Assert.Equal(expected, actual);
		}
	}

	[Fact]
	public void Variant_AcceptsLuauNumbers()
	{
		Assert.Equal(5.0, PTVariant.New(5.0).Value);
		Assert.Equal(1.5, PTVariant.New(1.5).Value);
	}
}
