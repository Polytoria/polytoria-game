// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Polytoria.Datamodel;
using Polytoria.Scripting;
using Polytoria.Shared;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Polytoria.Tests;

public class PTSignalConnectionTest : WorldTest
{
	private readonly List<string> _log = [];
	private readonly FakeProvider _provider = new();

	private PTCallback Log(string name, Action? then = null)
	{
		return new(_ =>
		{
			_log.Add(name);
			then?.Invoke();
		})
		{ LangProvider = _provider };
	}

	private static void Fire(PTSignal signal, bool single)
	{
		if (single)
			signal.InvokeOne("x");
		else
			signal.Invoke("x", "y");
	}

	[Theory, InlineData(false), InlineData(true)]
	public void Invoke_CallsLastConnectedFirst(bool single)
	{
		PTSignal signal = new();
		signal.Connect(Log("a"));
		signal.Connect(Log("b"));
		signal.Connect(Log("c"));

		Fire(signal, single);

		Assert.Equal(["c", "b", "a"], _log);
	}

	[Fact]
	public void ConnectNull_LeavesTheSignalWorking()
	{
		PTSignal signal = new();
		signal.Connect(Log("a"));

		Assert.Throws<ArgumentNullException>(() => signal.Connect((PTCallback)null!));
		signal.Invoke();
		signal.DisconnectAll();

		Assert.Equal(["a"], _log);
		Assert.False(signal.HasConnections);
	}

	[Theory, InlineData(false), InlineData(true)]
	public void HandlerDisconnectsEarlierOne_OthersRunOnce(bool single)
	{
		PTSignal signal = new();
		PTCallback a = Log("a");
		signal.Connect(a);
		signal.Connect(Log("b"));
		signal.Connect(Log("c", () => signal.Disconnect(a)));

		Fire(signal, single);
		Assert.Equal(["c", "b"], _log);

		Fire(signal, single);
		Assert.Equal(["c", "b", "c", "b"], _log);
	}

	[Theory, InlineData(false), InlineData(true)]
	public void HandlerDisconnectsItselfAndEarlierOne_RestStillRuns(bool single)
	{
		PTSignal signal = new();
		PTCallback a = Log("a");
		PTCallback? c = null;
		c = Log("c", () =>
		{
			signal.Disconnect(a);
			signal.Disconnect(c!);
		});
		signal.Connect(a);
		signal.Connect(Log("b"));
		signal.Connect(c);

		Fire(signal, single);
		Fire(signal, single);

		Assert.Equal(["c", "b", "b"], _log);
	}

	[Theory, InlineData(false), InlineData(true)]
	public void HandlerDisconnectsAll_PendingOnesDoNotRun(bool single)
	{
		PTSignal signal = new();
		signal.Connect(Log("a"));
		signal.Connect(Log("b"));
		signal.Connect(Log("c", signal.DisconnectAll));

		Fire(signal, single);
		Fire(signal, single);

		Assert.Equal(["c"], _log);
	}

	[Theory, InlineData(false), InlineData(true)]
	public void HandlerConnectsAnother_RunsFromNextInvoke(bool single)
	{
		PTSignal signal = new();
		PTCallback late = Log("late");
		signal.Connect(Log("a"));
		signal.Connect(Log("b", () => signal.Connect(late)));

		Fire(signal, single);
		Assert.Equal(["b", "a"], _log);

		_log.Clear();
		Fire(signal, single);
		Assert.Equal(["late", "b", "a"], _log);
	}

	[Fact]
	public void HandlerReplacesAllConnections_NewOneRunsFromNextInvoke()
	{
		PTSignal signal = new();
		signal.Connect(Log("a"));
		signal.Connect(Log("b", () =>
		{
			signal.DisconnectAll();
			signal.Connect(Log("new"));
		}));

		signal.Invoke();
		Assert.Equal(["b"], _log);

		signal.Invoke();
		Assert.Equal(["b", "new"], _log);
	}

	[Theory, InlineData(false), InlineData(true)]
	public void NestedInvokeDisconnects_OuterInvokeSkipsIt(bool single)
	{
		PTSignal signal = new();
		PTCallback a = Log("a");
		int depth = 0;
		signal.Connect(a);
		signal.Connect(Log("b"));
		signal.Connect(Log("c", () =>
		{
			if (++depth == 1)
				Fire(signal, single);
			else
				signal.Disconnect(a);
		}));

		Fire(signal, single);

		Assert.Equal(["c", "c", "b", "b"], _log);
	}

	[Fact]
	public void HandlerDestroysOwner_ParentIsStillUpdated()
	{
		Part parent = World.New<Part>(World.Environment);
		Part child = World.New<Part>(parent);
		parent.ChildRemoved.Connect(Log("a"));
		parent.ChildRemoved.Connect(Log("b", () => parent.Delete()));

		child.Parent = World.Environment;

		Assert.Equal(["b"], _log);
		Assert.Equal(World.Environment, child.Parent);
	}

	[Fact]
	public async Task ManyOnceAndWait_AllFireOnce()
	{
		PTSignal signal = new();
		int count = 0;
		for (int i = 0; i < 10000; i++)
			signal.Once(new PTCallback(_ => count++));
		Task<object?[]>[] waits = [.. Enumerable.Range(0, 10).Select(_ => signal.Wait())];

		signal.Invoke("x");
		signal.Invoke("y");

		Assert.Equal(10000, count);
		foreach (object?[] result in await Task.WhenAll(waits))
			Assert.Equal(["x"], result);
	}

	[Fact]
	public void DestroyedObject_FreesCallbacksOfTypedSignals()
	{
		Part first = World.New<Part>(World.Environment);
		Part second = World.New<Part>(World.Environment);
		PTCallback own = Log("own");
		PTCallback shared = Log("shared");
		first.ChildAdded.Connect(own);
		first.ChildAdded.Connect(shared);
		second.ChildAdded.Connect(shared);

		first.Delete();
		Assert.Equal([own], _provider.Freed);

		World.New<Part>(second);
		Assert.Equal(["shared"], _log);

		second.Delete();
		Assert.Equal([own, shared], _provider.Freed);
	}

	[Fact]
	public void Once_FreesCallbackAfterItRan()
	{
		PTSignal signal = new();
		PTCallback callback = Log("ran", () => Assert.Empty(_provider.Freed));
		signal.Once(callback);

		signal.Invoke();

		Assert.Equal(["ran"], _log);
		Assert.Equal([callback], _provider.Freed);
	}

	[Fact]
	public void Once_KeepsCallbackWhenOtherSignalDisconnects()
	{
		PTSignal first = new();
		PTSignal second = new();
		PTSignal third = new();
		PTCallback callback = Log("ran");
		first.Once(callback);
		second.Once(callback);

		third.Connect(callback).Disconnect();
		first.Invoke();
		Assert.Empty(_provider.Freed);

		second.Invoke();
		Assert.Equal(["ran", "ran"], _log);
		Assert.Equal([callback], _provider.Freed);
	}

	[Fact]
	public void DisconnectAll_FreesPendingOnce()
	{
		PTSignal signal = new();
		PTCallback callback = Log("ran");
		signal.Once(callback);

		signal.DisconnectAll();
		signal.Invoke();

		Assert.Empty(_log);
		Assert.Equal([callback], _provider.Freed);
	}

	[Fact]
	public void DisconnectAll_LeavesNothingForScriptCleanup()
	{
		ServerScript first = World.New<ServerScript>(World.Environment);
		ServerScript second = World.New<ServerScript>(World.Environment);
		PTSignal cleared = new();
		PTSignal kept = new();
		int unsubscribed = 0;
		cleared.Unsubscribed += () => unsubscribed++;
		foreach (PTSignal signal in new[] { cleared, kept })
		{
			signal.Connect(new PTCallback(_ => _log.Add("first")) { FromScript = first });
			signal.Connect(new PTCallback(_ => _log.Add("second")) { FromScript = second });
		}

		cleared.DisconnectAll();
		cleared.Connect(Log("reconnected"));
		PTSignal.CleanupScript(first);
		cleared.Invoke();
		kept.Invoke();

		Assert.Equal(0, unsubscribed);
		Assert.Equal(["reconnected", "second"], _log);
	}

	[Fact]
	public void ScriptClosedByItsHandler_OtherScriptsStillRun()
	{
		ServerScript closing = World.New<ServerScript>(World.Environment);
		ServerScript other = World.New<ServerScript>(World.Environment);
		PTSignal signal = new();
		signal.Connect(new PTCallback(_ => _log.Add("closed")) { FromScript = closing });
		signal.Connect(new PTCallback(_ => _log.Add("other")) { FromScript = other });
		signal.Connect(new PTCallback(_ => PTSignal.CleanupScript(closing)) { FromScript = closing });

		signal.Invoke();

		Assert.Equal(["other"], _log);
	}

	[Fact]
	public async Task TypedInvoke_PassesSameArgumentsToEveryKindOfHandler()
	{
		PTSignal<string> one = new();
		PTSignal<int, string> two = new();
		List<object?> received = [];
		one.Connect(new PTCallback(args => received.AddRange(args)));
		one.Connect((string arg) => received.Add(arg));
		one.Once((string arg) => received.Add(arg));
		two.Connect(new PTCallback(args => received.AddRange(args)));
		two.Connect((int number, string text) => received.AddRange([number, text]));
		Task<object?[]> waitOne = one.Wait();
		Task<object?[]> waitTwo = two.Wait();

		one.Invoke("a");
		two.Invoke(1, "b");

		Assert.Equal(["a", "a", "a", 1, "b", 1, "b"], received);
		Assert.Equal(["a"], await waitOne);
		Assert.Equal([1, "b"], await waitTwo);
	}

	[Fact]
	public void TypedInvoke_OtherArgumentCount_IsPassedThrough()
	{
		PTSignal<string> signal = new();
		List<int> counts = [];
		signal.Connect(new PTCallback(args => counts.Add(args.Length)));

		signal.Invoke();
		signal.Invoke("a", "b");

		Assert.Equal([0, 2], counts);
	}

	[Fact]
	public void TypedInvoke_WithoutConnections_DoesNotAllocate()
	{
		PTSignal<double> signal = new();
		signal.Invoke(0.5);

		long before = GC.GetAllocatedBytesForCurrentThread();
		for (int i = 0; i < 1000; i++)
			signal.Invoke(0.5);

		Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
	}

	private sealed class FakeProvider : IScriptLanguageProvider
	{
		public List<PTCallback> Freed { get; } = [];

		public void FreePTCallback(PTCallback callback) => Freed.Add(callback);

		public void Run(Script script) { }
		public void Close(Script script) { }
		public byte[] CompileSource(string source) => [];
		public Task CallAsync(Script script, string funcName, object?[]? args) => Task.CompletedTask;
		public void CallUpdate(Script script, double delta) { }
		public void CallFixedUpdate(Script script, double delta) { }
		public bool IsReferenced(NetworkedObject obj) => false;
		public void Dispose() { }
	}
}
