// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Shared.Misc;
using System;
using System.Collections.Generic;

namespace Polytoria.Tests;

public class ProcessListTest
{
	private readonly ProcessList _list = new();
	private readonly List<string> _calls = [];

	private ProcessList.Entry Add(string name) => _list.Add(_ => _calls.Add(name));

	[Fact]
	public void Run_CallsInOrderOfRegistration()
	{
		Add("a");
		ProcessList.Entry b = Add("b");
		Add("c");
		_list.Run(0);
		Assert.Equal(["a", "b", "c"], _calls);

		_calls.Clear();
		_list.Remove(b);
		Add("b");
		_list.Run(0);
		Assert.Equal(["a", "c", "b"], _calls);
	}

	[Fact]
	public void Run_PassesDelta()
	{
		double received = 0;
		_list.Add(delta => received = delta);
		_list.Run(0.25);
		Assert.Equal(0.25, received);
	}

	[Fact]
	public void ChangesDuringRun_ApplyToTheNextRun()
	{
		ProcessList.Entry? last = null;
		ProcessList.Entry? first = null;
		first = _list.Add(_ =>
		{
			_calls.Add("first");
			_list.Remove(first!);
			_list.Remove(last!);
			Add("added");
		});
		last = Add("last");

		_list.Run(0);
		Assert.Equal(["first", "last"], _calls);

		_calls.Clear();
		_list.Run(0);
		Assert.Equal(["added"], _calls);
	}

	[Fact]
	public void NestedRun_LeavesTheOuterRunIntact()
	{
		ProcessList.Entry removed = Add("removed");
		bool nested = false;
		_list.Add(_ =>
		{
			if (nested) return;
			nested = true;
			_list.Remove(removed);
			_list.Run(0);
		});
		Add("last");

		_list.Run(0);
		Assert.Equal(["removed", "removed", "last", "last"], _calls);

		_calls.Clear();
		_list.Run(0);
		Assert.Equal(["last"], _calls);
	}

	[Fact]
	public void ThrowingCallback_DoesNotBreakLaterRuns()
	{
		ProcessList.Entry throwing = _list.Add(_ => throw new InvalidOperationException());
		Add("a");
		Assert.Throws<InvalidOperationException>(() => _list.Run(0));

		_list.Remove(throwing);
		_list.Run(0);
		Assert.Equal(["a"], _calls);
	}

	[Theory]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(3)]
	public void RandomChanges_MatchMulticastDelegate(int seed)
	{
		ProcessList.Entry?[] entries = new ProcessList.Entry?[ObjectCount];
		List<int> actual = Simulate(seed,
			(id, callback) => entries[id] = _list.Add(callback),
			(id, _) => _list.Remove(entries[id]!),
			() => _list.Run(0));

		Action<double>? multicast = null;
		List<int> expected = Simulate(seed,
			(_, callback) => multicast += callback,
			(_, callback) => multicast -= callback,
			() => multicast?.Invoke(0));

		Assert.NotEmpty(expected);
		Assert.Equal(expected, actual);
	}

	private const int ObjectCount = 40;

	/// <summary>
	/// Registers and unregisters objects at random, between runs and from inside the callbacks, and returns the called objects
	/// </summary>
	private static List<int> Simulate(int seed, Action<int, Action<double>> add, Action<int, Action<double>> remove, Action run)
	{
		Random random = new(seed);
		List<int> calls = [];
		bool[] registered = new bool[ObjectCount];
		Action<double>[] callbacks = new Action<double>[ObjectCount];

		void Toggle()
		{
			int id = random.Next(ObjectCount);
			registered[id] = !registered[id];
			(registered[id] ? add : remove)(id, callbacks[id]);
		}

		for (int i = 0; i < ObjectCount; i++)
		{
			int id = i;
			callbacks[id] = _ =>
			{
				calls.Add(id);
				if (random.Next(4) == 0) Toggle();
			};
		}

		for (int i = 0; i < 200; i++)
		{
			for (int change = random.Next(5); change > 0; change--) Toggle();
			run();
		}

		return calls;
	}
}
