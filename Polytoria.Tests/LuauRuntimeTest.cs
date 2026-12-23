// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Scripting.Libraries;
using Polytoria.Scripting.Luau;
using Polytoria.Shared;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Polytoria.Tests;

public sealed class LuauRuntimeTest : IDisposable
{
	private readonly LuauProvider _provider = new();
	private readonly LuaState _state = new();

	public LuauRuntimeTest()
	{
		_state.OpenLibs();
	}

	public void Dispose()
	{
		_state.Dispose();
		_provider.Dispose();
	}

	private LuaState Load(string source)
	{
		LuaState thread = LuauProvider.NewThread(_state);
		thread.Load("test", LuaState.Compile(source));
		return thread;
	}

	private LuaState Run(string source)
	{
		LuaState thread = Load(source);
		Assert.Equal(LuaStatus.OK, thread.Resume());
		return thread;
	}

	private object? Convert(string source)
	{
		return _provider.LuaToObject(Run(source), -1);
	}

	[Theory]
	[InlineData(0, 1000)]
	[InlineData(-1, 1000)]
	[InlineData(double.NaN, 1000)]
	[InlineData(1e-7, 1001)]
	[InlineData(1e-6, 1001)]
	[InlineData(0.5, 501_000)]
	[InlineData(1e14, ulong.MaxValue)]
	[InlineData(double.PositiveInfinity, ulong.MaxValue)]
	public void GetWaitTarget_AddsTheDuration(double seconds, ulong expected)
	{
		Assert.Equal(expected, Globals.GetWaitTarget(1000, seconds));
	}

	[Fact]
	public void GetWaitTarget_DoesNotOverflow()
	{
		Assert.Equal(ulong.MaxValue, Globals.GetWaitTarget(ulong.MaxValue - 10, 1));
	}

	[Theory]
	[InlineData("")]
	[InlineData("text")]
	[InlineData("a\0b")]
	[InlineData("h\u00e9llo \U0001F600")]
	public void PushString_KeepsTheWholeString(string value)
	{
		_state.PushString(value);
		Assert.Equal(value, _state.ToString(-1));
	}

	[Theory]
	[InlineData('a')]
	[InlineData('\u20ac')]
	public void PushString_KeepsLongStrings(char c)
	{
		string value = new(c, 10_000);
		_state.PushString(value);
		Assert.Equal(value, _state.ToString(-1));
	}

	[Fact]
	public void PushString_PushesNilForNull()
	{
		_state.PushString(null);
		Assert.True(_state.IsNil(-1));
	}

	[Fact]
	public void PushObject_KeepsTheObjectAliveUntilItIsCollected()
	{
		WeakReference reference = PushTemporaryObject();
		GC.Collect();
		Assert.True(reference.IsAlive);

		_state.Pop(1);
		_state.GarbageCollector(LuaGC.Collect, 0);
		GC.Collect();
		Assert.False(reference.IsAlive);
	}

	[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
	private WeakReference PushTemporaryObject()
	{
		object obj = new();
		_state.PushObject(obj);
		return new(obj);
	}

	[Fact]
	public void ResumeError_RaisesTheErrorWhereTheThreadYielded()
	{
		LuaState thread = Load("return xpcall(function() coroutine.yield() end, function(e) return e .. '!' end)");
		Assert.Equal(LuaStatus.Yield, thread.Resume());

		thread.PushString("failed");
		Assert.Equal(LuaStatus.OK, thread.ResumeError());
		Assert.False(thread.ToBoolean(1));
		Assert.Equal("failed!", thread.ToString(2));
	}

	[Fact]
	public void ResumeError_EndsTheThreadIfTheErrorIsNotCaught()
	{
		LuaState thread = Load("coroutine.yield()");
		Assert.Equal(LuaStatus.Yield, thread.Resume());

		thread.PushString("failed");
		Assert.Equal(LuaStatus.ErrRun, thread.ResumeError());
		Assert.Equal("failed", thread.ToString(-1));
		Assert.False(thread.IsAlive);
	}

	[Fact]
	public void CloneTable_DoesNotShareChanges()
	{
		LuaState thread = Run("return table.freeze({ a = 1 })");
		thread.CloneTable(-1);
		thread.PushNumber(2);
		thread.SetField(-2, "a");

		thread.GetField(-1, "a");
		Assert.Equal(2, thread.ToNumber(-1));
		thread.GetField(-3, "a");
		Assert.Equal(1, thread.ToNumber(-1));
	}

	[Theory]
	[InlineData("return { 1, 2, 3 }", new[] { 1.0, 2.0, 3.0 })]
	[InlineData("local t = {} t[3] = 3 t[2] = 2 t[1] = 1 return t", new[] { 1.0, 2.0, 3.0 })]
	public void LuaToObject_ConvertsSequencesToArrays(string source, double[] expected)
	{
		Assert.Equal(expected.Cast<object?>(), Assert.IsType<object?[]>(Convert(source)));
	}

	[Fact]
	public void LuaToObject_FillsHolesWithNull()
	{
		Assert.Equal([1.0, null, 3.0], Assert.IsType<object?[]>(Convert("return { 1, nil, 3 }")));
		Assert.Equal([null, null, 1.0], Assert.IsType<object?[]>(Convert("return { [3] = 1 }")));
		Assert.Equal(100_000, Assert.IsType<object?[]>(Convert("return { [100000] = 1 }")).Length);
	}

	[Fact]
	public void LuaToObject_ConvertsHugeIndexesToDictionary()
	{
		var dict = Assert.IsType<Dictionary<object, object?>>(Convert("return { [1] = 'a', [2 ^ 30] = 'b' }"));
		Assert.Equal(2, dict.Count);
		Assert.Equal("a", dict[1]);
		Assert.Equal("b", dict[1 << 30]);
	}

	[Fact]
	public void LuaToObject_PutsIndexesFirstInMixedTables()
	{
		var dict = Assert.IsType<Dictionary<object, object?>>(Convert("return { x = 1, 9, 8, [10] = 7, [-1] = 6, [1.5] = 5 }"));
		Assert.Equal([1, 2, 10], dict.Keys.Take(3));
		Assert.Equal(new HashSet<object> { "x", -1.0, 1.5 }, dict.Keys.Skip(3).ToHashSet());
		Assert.Equal([9.0, 8.0, 7.0], dict.Values.Take(3));
	}

	[Fact]
	public void LuaToObject_ConvertsEmptyTableToDictionary()
	{
		Assert.Empty(Assert.IsType<Dictionary<object, object?>>(Convert("return {}")));
	}

	[Fact]
	public void LuaToObject_ReplacesCircularReferencesOnly()
	{
		var array = Assert.IsType<object?[]>(Convert("local shared = { 1 } local t = { shared, shared } t[3] = t t[4] = { t } return t"));
		Assert.Equal([1.0], Assert.IsType<object?[]>(array[0]));
		Assert.Equal([1.0], Assert.IsType<object?[]>(array[1]));
		Assert.Null(array[2]);
		Assert.Equal([null], Assert.IsType<object?[]>(array[3]));
	}

	[Fact]
	public void Tables_SurviveDeepNesting()
	{
		const int Depth = 150;
		LuaState thread = Run($"local t = {{ 'end' }} for i = 2, {Depth} do t = {{ t }} end return t");
		int top = thread.GetTop();

		for (int round = 0; round < 2; round++)
		{
			object? value = _provider.LuaToObject(thread, -1);
			Assert.Equal(top + round, thread.GetTop());

			_provider.PushValueToLua(thread, value);
			for (int i = 0; i < Depth; i++)
				value = Assert.Single(Assert.IsType<object?[]>(value));
			Assert.Equal("end", value);
		}
	}

	[Theory]
	[InlineData(5_000)]
	[InlineData(100_000)]
	public void LuaToObject_RejectsExtremelyDeepTables(int depth)
	{
		LuaState thread = Run($"local t = {{}} for i = 2, {depth} do t = {{ t }} end return t");
		int top = thread.GetTop();
		Assert.ThrowsAny<Exception>(() => _provider.LuaToObject(thread, -1));
		Assert.Equal(top, thread.GetTop());
	}

	[Theory]
	[InlineData("1e40", 1e40)]
	[InlineData("1e-30", 1e-30)]
	[InlineData("-12", -12.0)]
	[InlineData("9007199254740991", 9007199254740991.0)]
	public void JsonParse_ReadsNumbersAsDouble(string json, double expected)
	{
		Assert.Equal(expected, (object?)LuaLibJSON.Parse(json));
	}

	[Theory]
	[InlineData(Math.PI)]
	[InlineData(0.1)]
	[InlineData(double.MaxValue)]
	public void JsonParse_RestoresSerializedNumbers(double value)
	{
		Assert.Equal(value, (object?)LuaLibJSON.Parse(LuaLibJSON.Serialize(value)));
	}
}
