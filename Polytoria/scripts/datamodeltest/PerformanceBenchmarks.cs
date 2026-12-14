// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Client;
using Polytoria.Client.Networking;
using Polytoria.Datamodel;
using Polytoria.Datamodel.Data;
using Polytoria.Datamodel.Services;
using Polytoria.Formats;
using Polytoria.Networking;
using Polytoria.Networking.Synchronizers;
using Polytoria.Scripting;
using Polytoria.Scripting.Luau;
using Polytoria.Shared;
using Polytoria.Utils;
using Polytoria.Utils.DTOs;
using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Polytoria.DatamodelTest;

// Opt-in, synchronous CPU benchmarks. Run in an optimized Debug build with -dmtest -benchmark.
internal static class PerformanceBenchmarks
{
	private const int Samples = 9;

	internal static void Run(World world, DatamodelBridge bridge, string suite)
	{
		if (suite is "" or "tree") Tree(world);
		if (suite is "" or "model") Model(world);
		if (suite is "" or "transforms") Transforms(world);
		if (suite is "" or "physics") Physical.BenchmarkContacts(world);
		if (suite is "" or "runtime") Runtime(world);
		if (suite is "" or "network") Network(world);
		if (suite is "" or "players") Offline(world, Players);
		if (suite == "render" || (suite == "" && !Globals.IsHeadless)) Render(world, bridge);
		if (suite is not ("" or "tree" or "model" or "transforms" or "physics" or "runtime" or "network" or "players" or "render"))
			throw new ArgumentException("Unknown benchmark suite", nameof(suite));
		GD.Print("Benchmarks completed");
	}

	internal static void Measure(string name, int count, Action action)
	{
		double[] times = new double[Samples];
		long[] bytes = new long[Samples];
		for (int i = 0; i < 2; i++) action();

		for (int sample = 0; sample < Samples; sample++)
		{
			long before = GC.GetAllocatedBytesForCurrentThread();
			long start = Stopwatch.GetTimestamp();
			for (int i = 0; i < count; i++) action();
			times[sample] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
			bytes[sample] = GC.GetAllocatedBytesForCurrentThread() - before;
		}

		Array.Sort(times);
		Array.Sort(bytes);
		GD.Print(FormattableString.Invariant($"BENCH {name} {count} {times[Samples / 2]:F4} {bytes[Samples / 2]}"));
	}

	private static void Tree(World world)
	{
		Folder tree = world.New<Folder>(world.Environment);
		for (int i = 0; i < 32; i++)
		{
			Folder group = world.New<Folder>(tree);
			for (int j = 0; j < 64; j++)
			{
				IntValue value = world.New<IntValue>(group);
				if (j % 16 == 0) value.AddTag("active");
			}
		}

		Instance last = tree.FindDescendant("Folder32.IntValue64") ?? throw new InvalidOperationException();
		Measure("tree.descendants", 100, () => Check(tree.GetDescendants().Length == 2080));
		Measure("tree.tagged", 100, () => Check(tree.GetDescendantsWithTag("active").Length == 128));
		Folder room = tree.FindChild<Folder>("Folder3")!;
		Measure("tree.classList", 5000, () => Check(room.GetChildrenOfClass("IntValue").Length == 64));
		Measure("tree.typedList", 5000, () => Check(room.GetChildrenOfClass<IntValue>().Length == 64));
		Measure("tree.missingTag", 100, () => Check(tree.GetDescendantsWithTag("absent").Length == 0));
		Measure("tree.firstClass", 100000, () => Check(tree.FindChildByClass("Folder") != null));
		Measure("tree.typed", 100000, () => Check(tree.FindChild<Folder>("Folder32") == last.Parent));
		Measure("tree.path", 50000, () => Check(tree.FindDescendant("Folder32.IntValue64") == last));
		Measure("tree.networkPath", 50000, () => Check(world.GetNetObj("World.Environment.Folder.Folder32.IntValue64") == last));
		Measure("tree.buildPath", 50000, () => Check(last.NetworkPath == "World.Environment.Folder.Folder32.IntValue64"));
		Measure("tree.networkDescendants", 100, () => Check(tree.GetNetworkDescendants().Length == 2080));
		Measure("tree.replicate", 100, () => Check(tree.GetReplicateDescendants().Length == 2080));
		Measure("tree.lifecycle", 10, () =>
		{
			Folder parent = world.New<Folder>(tree);
			for (int i = 0; i < 100; i++) world.New<IntValue>(parent);
			parent.Delete();
			Check(parent.IsDeleted);
		});
		tree.Delete();

		Folder branch = world.New<Folder>(world.Environment);
		var endpoint = new NetworkedObject { Root = world, Name = "Endpoint", NetworkParent = branch };
		Folder nested = world.New<Folder>(branch);
		var nestedEndpoint = new NetworkedObject { Root = world, Name = "Child", NetworkParent = nested };
		var hidden = Globals.LoadInstance<ServerHidden>(world);
		hidden.NetworkParent = branch;
		var secret = world.New<IntValue>(hidden);
		Check(branch.GetNetworkedChildren() is [var a, var b, var c] && a == nested && b == hidden && c == endpoint);
		NetworkedObject[] snapshot = branch.GetNetworkDescendants();
		Check(snapshot.Length == 5 && snapshot[0] == endpoint && snapshot[1] == nested && snapshot[2] == nestedEndpoint &&
			snapshot[3] == hidden && snapshot[4] == secret);
		Check(branch.GetReplicateDescendants().AsSpan().SequenceEqual(snapshot.AsSpan(0, 4)));
		Check(hidden.GetReplicateDescendants().Length == 0);
		branch.ForceDelete();
	}

	private static void Model(World world)
	{
		var model = world.New<InstanceValue>(world.Environment);
		model.Name = "SampleModel";
		for (int i = 0; i < 8; i++)
		{
			Folder folder = world.New<Folder>(model);
			folder.Name = "Room" + i;
			for (int j = 0; j < 8; j++)
			{
				Part p = world.New<Part>(folder);
				p.Name = "Block" + j;
				p.Size = new Vector3(1 + i, 2, 1 + j);
				p.Position = new Vector3(i * 3, 5, j * 2);
				p.Rotation = new Vector3(0, j * 10, 0);
				p.Color = new Color(i / 8f, j / 8f, 0.75f);
				p.Material = j % 2 == 0 ? Part.PartMaterialEnum.Brick : Part.PartMaterialEnum.SmoothPlastic;
				if (j % 4 == 0) world.New<IntValue>(p).Value = i * 8 + j;
			}
		}
		model.Value = model.FindDescendant("Room7.Block4");
		Dynamic.FlushTransformUpdates();

		// Use stable IDs to make serialized output comparable across process runs.
		int id = 0;
		Instance[] objects = [model, .. model.GetDescendants()];
		foreach (Instance obj in objects)
		{
			world.UnregisterObject(obj);
			obj.ObjectID = "benchmark-" + id++;
		}
		Check(id == 89);
		byte[] json = System.Text.Encoding.UTF8.GetBytes(PolyFormat.SaveModelAsJSON(model));
		byte[] compressed = PolyFormat.SaveCompressedModelAsByte(model);
		Check(PolyFormat.DecompressPolyContent(compressed).AsSpan().SequenceEqual(json));
		GD.Print("Model bytes ", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(json)));
		Measure("model.save", 20, () => Check(PolyFormat.SaveModel(model).Objects[0].Children.Length == 8));
		Measure("model.json", 10, () => Check(PolyFormat.SaveModelAsJSON(model).Length > 0));
		Measure("model.compress", 5, () => Check(PolyFormat.SaveCompressedModelAsByte(model).Length == compressed.Length));
		Measure("model.decompress", 100, () => Check(PolyFormat.DecompressPolyContent(compressed).Length == json.Length));
		Measure("model.parse", 10, () => Check(PolyFormat.ReadRootDataBytes(json).Objects[0].Children.Length == 8));
		Part from = (Part)model.Value!;
		Part to = world.New<Part>(world.Environment);
		Measure("model.copy", 500, () => NetworkedObject.CopyProperties(from, to));
		Check(to.Color == from.Color && to.Material == from.Material && to.CastShadows == from.CastShadows);
		to.Delete();
		Measure("model.clone", 2, () =>
		{
			InstanceValue clone = (InstanceValue)model.Clone(world.Environment);
			Check(clone.Value == clone.FindDescendant("Room7.Block4"));
			Check(clone.Value is Part block && block.Color == from.Color && block.Material == from.Material &&
				block.Size.IsEqualApprox(from.Size) && block.Position.IsEqualApprox(from.Position));
			clone.Delete();
		});
		model.Delete();

		Measure("model.load", 2, () =>
		{
			var loaded = (InstanceValue)PolyFormat.LoadModel(world, json, world.Environment)!;
			Check(loaded.Value is Part && loaded.Value == loaded.FindDescendant("Room7.Block4"));
			Part block = (Part)loaded.Value!;
			Check(block.Position.IsEqualApprox(new(21, 5, 8)) && block.Size.IsEqualApprox(new(8, 2, 5)));
			Check(block.Material == Part.PartMaterialEnum.Brick && block.FindChild<IntValue>("IntValue")?.Value == 60);
			loaded.Delete();
		});
		// IData structs retain independent storage, including mutable color stops.
		var emitter = world.New<Particles>(world.Environment);
		var copy = (Particles)emitter.Clone(world.Environment);
		Check(copy.Color.PointCount == emitter.Color.PointCount && copy.Color.PointCount > 0);
		copy.Color.Clear();
		Check(copy.Color.PointCount == 0 && emitter.Color.PointCount > 0);
		emitter.Delete();
		copy.Delete();
		LinkedModels(world);
	}

	private static void LinkedModels(World world)
	{
		const string partID = "benchmark-leaf", roomID = "benchmark-room";
		const string leafFile = "benchmark-leaf.model", roomFile = "benchmark-room.model";
		static byte[] Leaf(int value) => PolyFormat.CompressPolyContent(System.Text.Encoding.UTF8.GetBytes($$"""
			{"FileType":1,"NonInstanceObjects":[],"Objects":[
				{"ClassName":"IntValue","Name":"Number","ID":"leaf","Properties":{"Value":{{value}}} }
			]}
			"""));
		world.IO.IndexToFile.Add(partID, leafFile);
		world.IO.IndexToFile.Add(roomID, roomFile);
		world.IO.FileStructure.Add(leafFile, Leaf(37));
		world.IO.FileStructure.Add(roomFile, """
			{"FileType":1,"NonInstanceObjects":[],"Objects":[
				{"ClassName":"Folder","Name":"Room","ID":"room","Children":[
					{"ClassName":"IntValue","Name":"Number","ID":"nested","LinkedModel":"benchmark-leaf"}
				]}
			]}
			"""u8.ToArray());

		try
		{
			var roomLinks = new PolyFormat.PolyObject[24];
			for (int i = 0; i < roomLinks.Length; i++)
				roomLinks[i] = new() { Name = "Room" + i, ID = "room-" + i, ClassName = "Folder", LinkedModel = roomID };
			var data = new PolyFormat.PolyRootData
			{
				FileType = PolyFormat.PolyFileType.Model,
				Objects = [new() { Name = "Level", ID = "level", ClassName = "Folder", Children = roomLinks }],
				NonInstanceObjects = []
			};

			void Load(int expected)
			{
				var loaded = PolyFormat.LoadModelFromRootData(world, data, world.Environment)!;
				Check(loaded.GetDescendants().Length == 48);
				var first = (IntValue)loaded.FindDescendant("Room0.Number")!;
				var last = (IntValue)loaded.FindDescendant("Room23.Number")!;
				Check(!ReferenceEquals(first, last) && first.Value == expected && last.Value == expected);
				loaded.Delete();
			}

			Measure("model.linked", 10, () => Load(37));
			world.IO.FileStructure[leafFile] = Leaf(42);
			Load(42);
		}
		finally
		{
			world.IO.IndexToFile.Remove(partID);
			world.IO.IndexToFile.Remove(roomID);
			world.IO.FileStructure.Remove(leafFile);
			world.IO.FileStructure.Remove(roomFile);
		}
	}

	private static void Transforms(World world)
	{
		Part parent = world.New<Part>(world.Environment);
		parent.Anchored = true;
		parent.Position = new Vector3(3, -1, 7);
		parent.Size = new Vector3(2, 4, 8);
		parent.Rotation = new Vector3(35, 75, 120);
		Part child = world.New<Part>(parent);
		child.Anchored = true;
		child.LocalSize = new Vector3(1.5f, 0.25f, 1.25f);
		child.LocalPosition = new Vector3(-1, 2, 4);
		child.LocalRotation = new Vector3(50, -20, 10);
		Dynamic.FlushTransformUpdates();

		Transform3D global = child.GDNode3D.GlobalTransform * Transform3D.Identity.Scaled(child.NodeSize);
		Transform3D local = child.GDNode3D.Transform * Transform3D.Identity.Scaled(child.NodeSize / parent.NodeSize);
		Check(child.GetGlobalTransform() == global && child.GetLocalTransform() == local);
		Check(child.Size == global.Basis.Scale && child.Position == global.Origin);
		Vector3 localPosition = local.Origin / parent.NodeSize;
		Measure("transform.position", 50000, () => Check(child.Position == global.Origin));
		Measure("transform.localPosition", 50000, () => Check(child.LocalPosition == localPosition));
		Measure("transform.global", 50000, () => Check(child.GetGlobalTransform().Origin == global.Origin));
		Measure("transform.local", 50000, () => Check(child.GetLocalTransform().Origin == local.Origin));
		Measure("transform.bounds", 10000, () => Check(child.GetSelfBound().HasVolume()));
		child.Shape = Part.ShapeEnum.Wedge;
		Measure("transform.wedge", 10000, () => Check(child.GetSelfBound().HasVolume()));
		Vector3 size = child.LocalSize;
		Quaternion rotation = child.LocalQuaternion;
		int move = 0;
		Measure("transform.localMove", 10000, () => child.LocalPosition = new Vector3(++move, 3, 5));
		Dynamic.FlushTransformUpdates();
		Check(child.LocalPosition == new Vector3(move, 3, 5));
		Check(child.LocalSize.IsEqualApprox(size) && child.LocalQuaternion.IsEqualApprox(rotation));
		Check(child.GDNode3D.Position == child.LocalPosition * parent.NodeSize);
		child.LocalPosition = new Vector3(float.NaN, 1, 2);
		Check(child.LocalPosition == new Vector3(0, 1, 2));

		// Imported nodes can carry a non-unit scale until the first local edit.
		Vector3 imported = new(0.5f, 4, 2);
		child.GDNode3D.Scale = imported;
		child.LocalPosition = new Vector3(-3, 5, 1);
		Check(child.GDNode3D.Scale.IsEqualApprox(Vector3.One));
		Check(child.LocalSize.IsEqualApprox(size * imported) && child.LocalPosition == new Vector3(-3, 5, 1));
		parent.Delete();

		Physical.CheckPositionSource(world);
		CheckQueuedTransforms(world);
		Bounds(world);
	}

	private static void Bounds(World world)
	{
		Model group = world.New<Model>(world.Environment);
		Model nested = world.New<Model>(group);
		Aabb? expected = null;
		for (int i = 0; i < 256; i++)
		{
			Part part = world.New<Part>(i < 128 ? nested : group);
			part.Position = new Vector3(i % 16, 1, i / 16);
			part.Size = new Vector3(i % 3 + 1, 2, 1);
			if (i % 3 == 0) part.Rotation = new Vector3(15, i, 45);
			if (i % 8 == 0) part.Shape = Part.ShapeEnum.Wedge;
			Aabb bounds = part.GetSelfBound();
			expected = expected?.Merge(bounds) ?? bounds;
		}
		Dynamic.FlushTransformUpdates();
		Check(group.GetBounds().IsEqualApprox(expected!.Value));
		Measure("transform.groupBounds", 25, () => Check(group.GetBounds().IsEqualApprox(expected.Value)));

		// Mesh nodes are outside the instance collection and may be nested or hidden.
		var holder = new Node3D();
		nested.GDNode3D.AddChild(holder);
		var mesh = new MeshInstance3D { Mesh = new BoxMesh(), Position = new Vector3(0, 64, 0) };
		holder.AddChild(mesh);
		Check(group.GetBounds().End.Y > 64);
		holder.Visible = false;
		Check(group.GetBounds().IsEqualApprox(expected.Value));
		group.Delete();
	}

	private static void CheckQueuedTransforms(World world)
	{
		Part first = world.New<Part>(world.Environment);
		Part second = world.New<Part>(world.Environment);
		Part removed = world.New<Part>(world.Environment);
		first.Position = second.Position = removed.Position = Vector3.Up;
		Dynamic.FlushTransformUpdates();

		int callbacks = 0;
		first.TransformChanged += () =>
		{
			second.Position = Vector3.Right;
			removed.Delete();
			Dynamic.FlushTransformUpdates();
		};
		second.TransformChanged += () => callbacks++;
		first.Position = Vector3.Forward;
		Dynamic.FlushTransformUpdates();
		Check(callbacks == 1 && second.Position == Vector3.Right && removed.IsDeleted);

		// A second update queued by an observer remains pending until the next flush.
		second.TransformChanged += () =>
		{
			if (callbacks == 2) second.Position = Vector3.Down;
		};
		second.Position = Vector3.Left;
		Dynamic.FlushTransformUpdates();
		Check(callbacks == 2);
		Dynamic.FlushTransformUpdates();
		Check(callbacks == 3 && second.Position == Vector3.Down);
		first.Delete();
		second.Delete();
	}

	private static void FirstBindings()
	{
		// One first-touch sample per process. Unlike the warm loops below this includes
		// constructing the reflected member tables for each exposed instance type.
		string[] names = ["Name", "Parent", "Position", "PropertyChanged", "FindChild", "GetChildren", "GetDescendants", "Destroy"];
		int count = 0, hits = 0;
		long before = GC.GetAllocatedBytesForCurrentThread();
		long start = Stopwatch.GetTimestamp();
		foreach (Type type in TypeRegistry.InstantiableTypes.Values)
		{
			if (!type.IsAssignableTo(typeof(Instance))) continue;
			foreach (string name in names)
			{
				if (ScriptService.GetScriptPropertyOfName(type, name) != null) hits++;
				hits += ScriptService.ResolveMethods(type, name, false).Methods.Length;
				count++;
			}
		}
		double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
		long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
		Check(hits > 0);
		GD.Print($"Binding matches {hits}");
		GD.Print(FormattableString.Invariant($"BENCH luau.firstBinding {count} {ms:F4} {bytes}"));
	}

	private static void Runtime(World world)
	{
		FirstBindings();
		int calls = 0;
		PTSignal signal = new();
		signal.Connect<string>(arg => { if (arg == "Name") calls++; });
		Measure("signal.one", 200000, () => signal.InvokeOne("Name"));
		Check(calls == Samples * 200000 + 2);
		calls = 0;
		for (int i = 1; i < 8; i++)
		{
			int listener = i;
			signal.Connect<string>(arg => { if (listener > 0 && arg == "Name") calls++; });
		}
		Measure("signal.eight", 50000, () => signal.InvokeOne("Name"));
		Check(calls == (Samples * 50000 + 2) * 8);

		ServerScript script = world.New<ServerScript>(world.ScriptService);
		script.Source = """
			local value = IntValue.New(script)
			local part = Part.New(Environment)
			part.Position = Vector3.New(1, 2, 3)
			local vec = Vector3.New(1, 2, 3)
			local v = Vector3Value.New(script)
			v.Value = vec
			value.Value = 42
			done = 0

			function Read()
				local sum = 0
				for i = 1, 20000 do sum += value.Value end
				assert(sum == 840000)
				done += 1
			end
			function Write()
				for i = 1, 20000 do value.Value = i end
				assert(value.Value == 20000)
				done += 1
			end
			function Method()
				for i = 1, 20000 do assert(script:FindChild("IntValue") == value) end
				done += 1
			end
			local attempt = 0
			function Missing()
				for i = 1, 200 do
					attempt += 1
					assert(part["optional" .. attempt] == nil)
				end
				done += 1
			end
			function Children()
				for i = 1, 10000 do assert(#script:GetChildren() == 2) end
				done += 1
			end
			function Vector()
				local x = v.Value.x
				for i = 1, 20000 do v.Value = v.Value + vec end
				assert(v.Value.x == x + 20000)
				done += 1
			end
			function Position()
				local sum = 0
				for i = 1, 20000 do sum += part.Position.y end
				assert(sum == 40000)
				done += 1
			end
			function Move()
				for i = 1, 20000 do part.Position = Vector3.New(i, 2, 3) end
				assert(part.Position.x == 20000)
				done += 1
			end
			function Cleanup()
				part:Destroy()
			end
			function ColorMath()
				local a = Color.New(0.25, 0.5, 0.75, 1)
				for i = 1, 10000 do
					local c = a * 0.5
					assert(c.R == 0.125)
				end
				done += 1
			end
			function Vector2Math()
				local a = Vector2.New(8, 4)
				local b = Vector2.New(-2, 1)
				for i = 1, 10000 do
					local c = (a + b) * 0.5
					assert(c.X == 3 and c.Y == 2.5)
				end
				done += 1
			end
			function QuaternionMath()
				local a = Quaternion.New(0, 0, 1, 0)
				local b = Quaternion.Identity
				for i = 1, 10000 do
					local c = a * b
					assert(c.Z == 1 and c.W == 0)
				end
				done += 1
			end
			function InlineEdit()
				local c = Color.New(0.5, 0, 0, 1)
				for i = 1, 10000 do
					c.G = c.R * 0.5
					assert(c.G == 0.25)
				end
				done += 1
			end
			function Construct()
				for i = 1, 10000 do
					local c = Color.New(i, 0.25, 0.5)
					local xy = Vector2.New(i, i + 1)
					local q = Quaternion.New(i, 0, 0, 1)
					assert(c.R == i and xy.X == i and q.X == i)
				end
				done += 1
			end
			function ConnectSignal()
				local hits = 0
				local connection = value.PropertyChanged:Connect(function(name)
					if name == "Value" then hits += 1 end
				end)
				for i = 1, 2000 do value.Value = i end
				connection:Disconnect()
				assert(hits == 2000)
				done += 1
			end
			local list = table.create(128, 5)
			local shared = script.Shared
			function Table()
				for i = 1, 200 do
					shared.data = list
					local copy = shared.data
					assert(#copy == 128 and copy[128] == 5)
				end
				done += 1
			end
			local text = json.serialize({data = list, id = 42})
			function Json()
				for i = 1, 100 do
					local copy = json.parse(text)
					assert(copy.id == 42 and #copy.data == 128)
				end
				done += 1
			end
			function Echo(...)
				return ...
			end
			function InstallUpdate()
				ticks = 0
				function _Update(dt)
					assert(dt > 0)
					ticks += 1
				end
				done += 1
			end
			""";
		script.Run();
		var state = script.LuauMainThread ?? throw new InvalidOperationException("Script failed");
		Measure("luau.idleUpdate", 50000, () => script.Process(1.0 / 60));
		int done = 0;
		foreach (string name in new[] { "Read", "Write", "Method", "Missing", "Children", "Vector", "Position", "Move", "ColorMath", "Vector2Math", "QuaternionMath", "InlineEdit", "Construct", "ConnectSignal", "Table", "Json" })
		{
			Measure("luau." + name, 1, () => script.LanguageProvider.CallAsync(script, name, null).GetAwaiter().GetResult());
			done += Samples + 2;
			state.GetGlobal("done");
			Check(state.ToNumber(-1) == done);
			state.Pop(1);
		}
		script.LanguageProvider.CallAsync(script, "InstallUpdate", null).GetAwaiter().GetResult();
		Measure("luau.update", 10000, () => script.Process(1.0 / 60));
		state.GetGlobal("ticks");
		Check(state.ToNumber(-1) == 10000 * Samples + 2);
		state.Pop(1);
		state.GetGlobal("Echo");
		var callback = (PTFunction)((LuauProvider)script.LanguageProvider).LuaToObject(state, -1, getAsFunction: true)!;
		state.Pop(1);
		object?[] arguments = [42d, true, null, "last"];
		Measure("luau.callback", 5000, () =>
		{
			var results = callback.CallDirect(arguments).GetAwaiter().GetResult();
			Check(results is [42d, true, null, "last"]);
		});
		Check(callback.CallDirect([]).GetAwaiter().GetResult().Length == 0);
		Check(script.LuauRentedThreads.Count == 0);
		script.LanguageProvider.CallAsync(script, "Cleanup", null).GetAwaiter().GetResult();
		ScriptStartup(world, (LuauProvider)script.LanguageProvider);
		script.Delete();
	}

	private static void ScriptStartup(World world, LuauProvider provider)
	{
		var script = world.New<ServerScript>(world.ScriptService);
		var name = ScriptService.EnumMap.First(pair => pair.Value == typeof(Part.PartMaterialEnum)).Key;
		int top = provider.GlobalLuaState.GetTop();
		void OpenAndEdit()
		{
			var state = provider.InitializeScript(script);
			if (script.Compatibility)
				state.GetGlobal(name);
			else
			{
				state.GetGlobal("Enums");
				state.GetField(-1, name);
			}
			Check(state.IsTable(-1));
			state.GetField(-1, "Brick");
			Check(state.IsUserData(-1));
			state.Pop(1);
			// Each environment must get a fresh table even if its predecessor edited it.
			state.PushNil();
			state.SetField(-2, "Brick");
			state.GetField(-1, "Brick");
			Check(state.IsNil(-1));
			state.SetTop(0);
			provider.Close(script);
		}
		Measure("luau.environment", 20, OpenAndEdit);
		script.Compatibility = true;
		OpenAndEdit();
		OpenAndEdit();
		Check(provider.GlobalLuaState.GetTop() == top);
		script.Delete();
	}

	// Exercise outgoing queues without starting an ENet worker or binding a socket.
	private static void Offline(World world, Action<World> run)
	{
		Check(world.Network.NetInstance == null);
		int previousPeer = world.Network.LocalPeerID;
		world.Network.LocalPeerID = 1;
		world.Network.NetInstance = new NetworkInstance();
		try
		{
			run(world);
		}
		finally
		{
			// No host was started, so there is no connection to flush or shut down.
			world.Network.NetInstance.IdToPeer.Clear();
			world.Network.NetInstance = null;
			world.Network.LocalPeerID = previousPeer;
		}
	}

	private static void Players(World world)
	{
		var players = world.Players;
		Player[] clients = new Player[32];
		for (int i = 0; i < clients.Length; i++)
		{
			Player player = clients[i] = Globals.LoadInstance<Player>(world)!;
			player.PeerID = i + 2;
			player.Name = "Client" + i;
			player.Parent = players;
			player.Anchored = true;
			player.Position = new Vector3(300 + i * 10, 4, 500);
			player.IsReady = i % 4 != 0;
			players.PeerIDToPlayer.Add(player.PeerID, player);
		}
		Check(players.AbsolutePlayersCount == 32);
		Measure("players.count", 50000, () => Check(players.PlayersCount == 24));
		Measure("players.list", 20000, () =>
		{
			var ready = players.GetPlayers();
			Check(ready.Length == 24 && ready[0] == clients[1] && ready[^1] == clients[^1]);
		});

		bool wasAuto = players.AutoNetworkOwnership;
		players.AutoNetworkOwnership = true;
		AutoOwnership ownership = new();
		Part[] bodies = new Part[512];
		for (int i = 0; i < bodies.Length; i++)
		{
			Part body = bodies[i] = world.New<Part>(world.Environment);
			world.RegisterNewNetworkedObject(body);
			body.Anchored = false;
			body.ExistInNetwork = true;
			body.Position = new Vector3(i % 32, 4, i / 32);
			ownership.Add(body);
		}
		Dynamic.FlushTransformUpdates();
		Measure("net.ownership", 20, () => ownership.UpdateOwners(world));
		// These players are inside the coarse bounds but outside the ownership sphere.
		for (int i = 0; i < clients.Length; i++) clients[i].Position = new Vector3(80 + i % 10, 80, 80);
		Measure("net.ownershipDense", 20, () => ownership.UpdateOwners(world));
		foreach (Part body in bodies) Check(body.NetTransformAuthority == 1);

		// The closest client is still joining. Only the next closest can be given ownership.
		for (int i = 0; i < clients.Length; i++) clients[i].Position = new Vector3(300 + i * 10, 4, 500);
		bodies[0].Position = clients[0].Position;
		ownership.UpdateOwners(world);
		Check(bodies[0].NetTransformAuthority == clients[1].PeerID);
		players.AutoNetworkOwnership = wasAuto;
		foreach (Part body in bodies) body.Delete();
		foreach (Player player in clients)
		{
			players.PeerIDToPlayer.Remove(player.PeerID);
			player.ForceDelete();
		}
	}

	private static void Network(World world)
	{
		CheckPacketBytes();
		Vector3 position = new(12, 45, -32);
		Vector3 velocity = new(1, 2, -3);
		byte[] data = TransformPayloadDto.ToArray(position, new Quaternion(Vector3.Up, 0.45f));
		byte[] entry = new byte[TransformPacket.SnapshotEntrySize];
		Quaternion q = new Quaternion(1, -3, 5, 2).Normalized();
		ulong high = UnitQuaternionDto.ToCompressed(q);
		uint compact = UnitQuaternionDto.ToCompressed32(q);
		Measure("net.encode64", 100000, () => Check(UnitQuaternionDto.ToCompressed(q) == high));
		Measure("net.encode32", 100000, () => Check(UnitQuaternionDto.ToCompressed32(q) == compact));
		Measure("net.decode64", 100000, () => Check(UnitQuaternionDto.FromCompressed(high).Y < 0));
		Measure("net.decode32", 100000, () => Check(UnitQuaternionDto.FromCompressed32(compact).Y < 0));
		Measure("net.writeEntry", 100000, () => TransformPacket.WriteEntry(entry, 7, data, 1, 1, 0, velocity, 0));
		Measure("net.readEntry", 100000, () => Check(TransformPacket.ReadEntry(entry, 1).Transform.Position == position));
		Measure("net.compact", 100000, () =>
		{
			int size = TransformPacket.CompactEntrySize(data, false, velocity, Vector3.Zero, Vector3.Zero);
			int length = TransformPacket.WriteCompactEntry(entry, 7, data, 1, 1, 0, velocity, Vector3.Zero, Vector3.Zero);
			Check(length == size);
		});

		Part part = world.New<Part>(world.Environment);
		var motion = part.Motion;
		var payload = TransformPayloadDto.FromArray(data);
		double time = 0;
		Measure("net.keepSample", 10000, () => motion.KeepSample(payload, time += 0.05, false, velocity));
		Check(motion.Samples.Count == 2 && motion.Samples[^1].Position == position);
		Interpolation(part);
		part.Delete();

		Part source = world.New<Part>(world.Environment);
		source.Size = new(3, 5, 6);
		source.Color = new(0.5f, 0.75f, 1, 0.25f);
		source.Material = Part.PartMaterialEnum.Brick;
		CheckReplication(source);
		CheckReplication(world.New<IntValue>(source));
		CheckReplication(world.New<BoolValue>(source));
		CheckReplication(world.New<Folder>(source));
		CheckReplication(world.New<Vector3Value>(source));
		var properties = source.GetNetPropReplicateData();
		Measure("net.replicatePart", 2000, () => Check(source.GetNetPropReplicateData().Length == properties.Length));
		Part replica = world.New<Part>(world.Environment);
		for (int i = 0; i < properties.Length; i++) properties[i].Sequence = -1;
		Measure("net.applyPart", 1000, () => replica.ApplyNetProps(properties, false));
		Check(replica.Size.IsEqualApprox(source.Size) && replica.Material == source.Material && replica.Color == new ColorDto(source.Color).ToColor());
		source.Delete();
		replica.Delete();

		Offline(world, static root =>
		{
			for (int peer = 2; peer <= 9; peer++) root.Network.NetInstance!.IdToPeer.TryAdd(peer, null!);
			root.Network.TransformSync.BenchmarkSnapshots();
			root.Network.PropSync.BenchmarkProperties();
		});
	}

	private static void Interpolation(Part part)
	{
		var motion = new NetMotion(part);
		Vector3 speed = new(4, 2, -8);
		Vector3 spin = Vector3.Up * 2;
		motion.Samples.Add(new(0, Vector3.Zero, Quaternion.Identity, speed, false, default));
		motion.Samples.Add(new(0.125, speed / 8, Quaternion.Identity, speed, false, default));
		int step = 0;
		Measure("net.interpolate", 20000, () =>
		{
			float t = (step++ % 8 + 1) / 64f;
			Check(motion.Interpolate(t, 1.0 / 64, false, out var p, out var q, out var settled));
			Check(p == t * speed && q == Quaternion.Identity && !settled);
		});

		motion.Samples[0] = motion.Samples[0] with { Spin = spin };
		motion.Samples[1] = motion.Samples[1] with { Rotation = new Quaternion(Vector3.Up, 0.25f), Spin = spin };
		Measure("net.spin", 20000, () =>
		{
			float t = (step++ % 8 + 1) / 64f;
			Check(motion.Interpolate(t, 1.0 / 64, false, out var p, out var q, out var settled));
			Check(p == t * speed && q.IsNormalized() && !settled);
		});

		// Print a digest so paired runs can compare the full trajectory on the same host.
		// The sequence includes stops, turns, discontinuities, snaps and expired samples.
		motion = new NetMotion(part);
		using System.IO.MemoryStream bytes = new();
		using System.IO.BinaryWriter output = new(bytes);
		for (int i = 0; i < 48; i++)
		{
			Vector3 position = speed * (i / 16f) + Vector3.Up * ((i / 11) * 2);
			Vector3 velocity = i % 7 == 0 ? Vector3.Zero : i % 7 == 6 ? speed * 2 : speed;
			motion.Samples.Add(new(i / 16.0, position, new Quaternion(Vector3.Up, i * 0.17f + i / 9),
				velocity, i % 13 == 0, i % 5 == 0 ? spin : Vector3.Zero));
		}
		for (int frame = 0; frame < 210; frame++)
		{
			bool advanced = motion.Interpolate(frame / 64.0, 1.0 / 64, frame == 0, out var p, out var q, out var settled);
			Check(advanced == (frame == 0 || frame % 4 != 0 || frame > 46 * 4));
			output.Write(advanced);
			Check(p.IsFinite() && q.IsNormalized());
			output.Write(p.X);
			output.Write(p.Y);
			output.Write(p.Z);
			output.Write(q.X);
			output.Write(q.Y);
			output.Write(q.Z);
			output.Write(q.W);
			output.Write(settled);
		}
		GD.Print("Interpolation SHA256 ", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes.ToArray())));
	}

	internal static object[] QueuedActions(NetworkInstance net, int count)
	{
		var field = typeof(NetworkInstance).GetField("_actionQueue", BindingFlags.Instance | BindingFlags.NonPublic)!;
		var queue = (System.Collections.IEnumerable)field.GetValue(net)!;
		return queue.Cast<object>().TakeLast(count).ToArray();
	}

	internal static byte[] ReadPacket(object action)
	{
		byte[] packet = (byte[])action.GetType().GetProperty("Data")!.GetValue(action)!;
		var message = InternalNetMsg.Deserialize(packet);
		Check(message.ByteArrays.Count == 1 && !message.BroadcastAll && message.OriginSender == 0);
		byte[] data = NetworkPropSync.DeserializeRpcArg<byte[]>(message.ByteArrays[0]);
		message.ByteArrays[0] = NetworkPropSync.SerializePropValue(data);
		if (!Globals.UseNetTrace) Check(packet.AsSpan().SequenceEqual(message.Serialize()));
		return data;
	}

	private static void CheckReplication(NetworkedObject instance)
	{
		var previous = instance.GetNetPropReplicateData();
		var current = instance.GetNetPropReplicateData();
		int index = 0;
		foreach (var prop in PropSyncRegistry.GetProps(instance.GetType()).Values)
		{
			object? value = prop.GetValue(instance);
			if (value is NetworkedObject obj) value = obj.GetObjectRef();
			if (value == null) continue;
			var entry = current[index];
			Check(entry.Index == prop.Index && entry.Sequence == previous[index].Sequence + 1);
			Check(entry.ValueRaw.AsSpan().SequenceEqual(prop.Serialize(value)));
			index++;
		}
		Check(index == current.Length);
	}

	private static void CheckPacketBytes()
	{
		using System.IO.MemoryStream bytes = new();
		Span<byte> buffer = stackalloc byte[64];
		Vector3 origin = new(2048, -1024, 512);
		Vector3[] positions =
		[
			origin, origin + new Vector3(1.0078125f, -2.0234375f, 511.96875f),
			new(0.25f, -2, 1), new(511.984375f, 0, 0), new(-80000, 2, 40000)
		];
		Quaternion rotation = new(0.5f, -0.5f, 0.5f, -0.5f);
		foreach (Vector3 position in positions)
		{
			byte[] data = TransformPayloadDto.ToArray(position, rotation);
			for (int i = 0; i < 16; i++)
			{
				Vector3 velocity = (i & 1) == 0 ? default : new(2.5f, -100000, 70000);
				Vector3 spin = (i & 2) == 0 ? default : new(100, -100, 2.4f);
				bool rest = (i & 4) != 0;
				byte flags = (byte)((rest ? TransformPacket.RestFlag : 0) | (i >> 3));
				double time = 10 + (i - 7) * 5.125;
				TransformPacket.WriteEntry(buffer, 43123, data, time, 10, flags, velocity, 82);
				var read = TransformPacket.ReadEntry(buffer, 10);
				Check(read.Transform.Position == position && read.Transform.RawRotation == UnitQuaternionDto.ToCompressed(rotation));
				Check(read.Index == 43123 && read.WriteSeq == 82 && read.Flags == flags);
				Check(read.Time == 10 + Math.Clamp(Math.Round((time - 10) * 1000), short.MinValue, short.MaxValue) / 1000);
				Check(read.Velocity == (velocity == default ? default : new Vector3(2.5f, -60000, 60000)));
				bytes.Write(buffer[..TransformPacket.SnapshotEntrySize]);
				int size = TransformPacket.CompactEntrySize(data, rest, velocity, spin, origin);
				int written = TransformPacket.WriteCompactEntry(buffer, 43123, data, time, 10, flags, velocity, spin, origin);
				Check(size == written);
				bytes.Write(buffer[..written]);
			}
		}

		byte[] sample = bytes.ToArray();
		foreach (int length in new[] { 0, 1, 31, 512, 1200 })
		{
			ReadOnlyMemory<byte> segment = sample.AsMemory(5, length);
			byte[] original = NetworkPropSync.SerializePropValue(segment.ToArray());
			Check(SerializeUtils.Serialize(segment).AsSpan().SequenceEqual(original));
		}
		string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes.ToArray()));
		// Golden bytes from the pre-optimization codec for all 80 full/compact pairs.
		Check(hash == "C189931B44E18E6D2E3270BAF6F056675DEE8BB0F6B70263A035726F08128D70");
	}

	private static void Render(World world, DatamodelBridge bridge)
	{
		if (Globals.IsHeadless) throw new InvalidOperationException("Rendering requires a display driver");
		world.Loaded.Invoke();
		Part[] parts = new Part[1024];
		for (int i = 0; i < parts.Length; i++)
		{
			Part part = parts[i] = world.New<Part>(world.Environment);
			part.Anchored = true;
			part.Position = new Vector3(i % 32, 1, i / 32);
		}
		bridge._Process(0);
		foreach (Part part in parts) bridge.CheckRenderedPart(part);
		bool toggle = false;
		Measure("render.sparse", 1000, () =>
		{
			toggle = !toggle;
			for (int i = 0; i < parts.Length; i += 128) parts[i].Color = toggle ? Colors.Red : Colors.Blue;
			bridge._Process(0);
		});
		Measure("render.recolor", 20, () =>
		{
			toggle = !toggle;
			foreach (Part part in parts) part.Color = toggle ? Colors.Red : Colors.Blue;
			bridge._Process(0);
		});
		foreach (Part part in parts) bridge.CheckRenderedPart(part);
		Measure("render.move", 20, () =>
		{
			toggle = !toggle;
			for (int i = 0; i < parts.Length; i++) parts[i].Position = new Vector3(i % 32, toggle ? 2 : 1, i / 32);
			bridge._Process(0);
		});
		foreach (Part part in parts) bridge.CheckRenderedPart(part);
		Measure("render.recheck", 20, () =>
		{
			foreach (Part part in parts) bridge.MarkDirty(part);
			bridge._Process(0);
		});
		Camera3D camera = new() { Position = new Vector3(16, 36, 36) };
		bridge.AddChild(camera);
		camera.LookAt(new Vector3(16, 1, 16));
		camera.MakeCurrent();
		// The benchmark calls ForceDraw synchronously without yielding an engine frame.
		// Commit transforms now so the renderer sees the camera and lighting we set.
		camera.ForceUpdateTransform();
		var light = new DirectionalLight3D { RotationDegrees = new Vector3(-75, 20, 0) };
		bridge.AddChild(light);
		light.ForceUpdateTransform();
		Measure("render.draw", 10, () =>
		{
			toggle = !toggle;
			for (int i = 0; i < parts.Length; i++)
			{
				if ((i & 1) == 0) parts[i].Position = new Vector3(i % 32, toggle ? 2 : 1, i / 32);
				else parts[i].Color = toggle ? Colors.Red : Colors.Blue;
			}
			bridge._Process(0);
			RenderingServer.ForceDraw(false);
			RenderingServer.ForceSync();
		});
		ScriptedFrames(world, bridge, parts);
		CheckRenderedPixels(bridge, camera, parts);
		light.QueueFree();
		camera.QueueFree();

		// Check simultaneous edits, swapping the last slot, and transitions between batches.
		Part first = parts[0];
		first.Color = new Color(1, 0, 0, 0.25f);
		bridge._Process(0);
		bridge.CheckRenderedPart(first);
		first.Position = new Vector3(1, 3, 5);
		first.Color = new Color(0, 0, 1, 0.75f);
		bridge._Process(0);
		bridge.CheckRenderedPart(first);
		first.Color = Colors.Red;
		bridge._Process(0);
		bridge.CheckRenderedPart(first);
		first.Position = new Vector3(600, 0, 0);
		first.Color = new Color(1, 0, 0, 0.25f);
		first.CastShadows = !first.CastShadows;
		bridge._Process(0);
		bridge.CheckRenderedPart(first);
		bridge.CheckRenderedPart(parts[^1]);
		first.IsHidden = true;
		bridge._Process(0);
		bridge.CheckRenderedPart(first);
		first.Color = Colors.Green;
		first.IsHidden = false;
		first.Shape = Part.ShapeEnum.Wedge;
		bridge._Process(0);
		bridge.CheckRenderedPart(first);
		first.Shape = Part.ShapeEnum.Brick;
		first.Material = Part.PartMaterialEnum.Brick;
		first.IsHeld = true;
		bridge.MarkDirty(first);
		bridge._Process(0);
		bridge.CheckRenderedPart(first);
		first.IsHeld = false;
		first.Material = Part.PartMaterialEnum.SmoothPlastic;
		foreach (Part part in parts)
		{
			part.Size = new Vector3(4, 1, 4);
			bridge.MarkDirty(part);
		}
		bridge._Process(0);
		first.Position = new Vector3(601, 0, 0);
		bridge._Process(0);
		first.Color = Colors.Red;
		bridge._Process(0);
		bridge.CheckRenderedPart(first);
		Measure("render.occluders", 10, bridge.RebuildBenchmarkOccluders);
		// Recolor across the threshold between fine and coarse chunks.
		for (int i = 1; i < 600; i++) bridge.RemovePart(parts[i]);
		first.Color = Colors.Blue;
		bridge._Process(0);
		bridge.CheckRenderedPart(first);
		for (int i = 1; i < 600; i++) bridge.AddPart(parts[i]);
		first.Color = Colors.Red;
		bridge._Process(0);
		bridge.CheckRenderedPart(first);
		Measure("render.rebatch", 2, () =>
		{
			foreach (Part part in parts) bridge.RemovePart(part);
			foreach (Part part in parts) bridge.AddPart(part);
			bridge._Process(0);
		});
		foreach (Part part in parts) bridge.CheckRenderedPart(part);
		CheckBatchChanges(bridge, parts);
		foreach (Part part in parts) part.Delete();
		bridge._Process(0);
		Check(bridge.SeparatedPartCount == 0);
		Shadows(world);
	}

	private static void CheckRenderedPixels(DatamodelBridge bridge, Camera3D camera, Part[] parts)
	{
		// Read back the viewport only after the timed draws. An empty render target or
		// stale GPU buffer must not make a faster timing look like an improvement.
		Godot.Image Draw(Color color)
		{
			foreach (Part part in parts) part.Color = color;
			bridge._Process(0);
			RenderingServer.ForceDraw(false);
			RenderingServer.ForceSync();
			return camera.GetViewport().GetTexture().GetImage();
		}

		using var red = Draw(Colors.Red);
		using var blue = Draw(Colors.Blue);
		Check(red.GetSize() == blue.GetSize() && red.GetWidth() > 0 && red.GetHeight() > 0);
		int changed = 0, sampled = 0;
		for (int y = 0; y < red.GetHeight(); y += 8)
		{
			for (int x = 0; x < red.GetWidth(); x += 8)
			{
				Color a = red.GetPixel(x, y), b = blue.GetPixel(x, y);
				if (a.R > a.B + 0.01f && b.B > b.R + 0.01f) changed++;
				sampled++;
			}
		}
		GD.Print($"Recolored viewport samples {changed}/{sampled}");
		Check(changed > sampled / 20);
	}

	private static void CheckBatchChanges(DatamodelBridge bridge, Part[] parts)
	{
		var random = new Random(231);
		for (int frame = 0; frame < 8; frame++)
		{
			// Alternate full and sparse edits while other slots move between chunks.
			for (int i = 0; i < parts.Length; i += (frame & 1) == 0 ? 1 : 29)
			{
				Part part = parts[i];
				// Choose exact half-floats so the Compatibility renderer can round-trip them too.
				part.Color = new Color(random.Next(1024) / 1024f, 0.125f, 0.375f, i % 5 == frame ? 0.375f : 1f);
				if (i >= 256) continue;
				part.IsHidden = random.Next(8) == 0;
				part.Position = new Vector3(random.Next(-500, 500), frame, i);
				part.Rotation = new Vector3(15, random.Next(-180, 180), 45);
				part.CastShadows = (i + frame) % 4 != 0;
				part.Material = (i + frame) % 3 == 0 ? Part.PartMaterialEnum.Brick : Part.PartMaterialEnum.SmoothPlastic;
			}
			bridge._Process(0);
			foreach (Part part in parts) bridge.CheckRenderedPart(part);
		}
	}

	private static void ScriptedFrames(World world, DatamodelBridge bridge, Part[] parts)
	{
		ServerScript script = world.New<ServerScript>(world.ScriptService);
		script.Source = """
			local blocks
			function Prepare(objects)
				assert(#objects == 1024)
				blocks = objects
				frames = 0
			end
			function _Update(dt)
				local up = frames % 2 == 0
				local delta = Vector3.New(0, up and 0.125 or -0.125, 0)
				local tint = Color.New(up and 0.5 or 0.25, 0.5, 1)
				for i, block in blocks do
					if i % 2 == 0 then
						block.Position = block.Position + delta
					else
						block.Color = tint
					end
				end
				frames += 1
			end
			""";
		script.Run();
		var state = script.LuauMainThread ?? throw new InvalidOperationException("Script failed");
		script.LanguageProvider.CallAsync(script, "Prepare", [parts]).GetAwaiter().GetResult();
		Vector3 original = parts[1].Position;
		Measure("render.scripted", 10, () =>
		{
			script.Process(1.0 / 60);
			bridge._Process(0);
			RenderingServer.ForceDraw(false);
			RenderingServer.ForceSync();
		});
		state.GetGlobal("frames");
		Check(state.ToNumber(-1) == 10 * Samples + 2);
		state.Pop(1);
		Check(parts[1].Position.IsEqualApprox(original) && parts[0].Color == new Color(0.25f, 0.5f, 1));
		foreach (Part part in parts) bridge.CheckRenderedPart(part);
		script.Delete();
	}

	private static void Shadows(World world)
	{
		PointLight[] lights = new PointLight[512];
		Random random = new(5351);
		for (int i = 0; i < lights.Length; i++)
		{
			PointLight light = lights[i] = world.New<PointLight>(world.Environment);
			light.Position = new Vector3(random.NextSingle() * 500, random.NextSingle() * 100, random.NextSingle() * 500);
			light.Range = 30 + random.NextSingle() * 50;
			light.Shadows = true;
		}
		Dynamic.FlushTransformUpdates();
		for (int i = 0; i < 10; i++) Light.UpdateShadowBudget(Vector3.Zero);
		int budget = Array.FindAll(lights, l => l.GDLight.ShadowEnabled).Length;
		if (budget > 0)
		{
			Check(budget is 4 or 8 or 16);
			// Independently check the per-pass limit on newly enabled shadows as the camera moves.
			var ranking = new (PointLight Light, float Score, bool Enabled)[lights.Length];
			for (int step = 0; step < 20; step++)
			{
				Vector3 pos = new(step * 22, 7, 300);
				for (int i = 0; i < lights.Length; i++)
				{
					var light = lights[i];
					float range = light.GDOmniLight.OmniRange;
					bool enabled = light.GDLight.ShadowEnabled;
					float score = light.GDLight.GlobalPosition.DistanceTo(pos) - range;
					ranking[i] = (light, enabled ? score - Mathf.Max(8f, range * 0.25f) : score, enabled);
				}
				Array.Sort(ranking, (a, b) => a.Score.CompareTo(b.Score));
				bool pending = Light.UpdateShadowBudget(pos);
				int requested = 0;
				for (int i = 0; i < ranking.Length; i++)
				{
					var (light, _, enabled) = ranking[i];
					bool expected = i < budget && (enabled || ++requested <= 2);
					Check(light.GDLight.ShadowEnabled == expected);
				}
				Check(pending == (requested > 2));
			}

			int x = 0;
			Measure("render.shadows", 100, () => Light.UpdateShadowBudget(new Vector3(x++ % 500, 7, 300)));
		}
		foreach (PointLight light in lights) light.Delete();
	}

	internal static void Check(bool success, [CallerArgumentExpression(nameof(success))] string? expression = null)
	{
		if (!success) throw new InvalidOperationException("Invalid benchmark result for " + expression);
	}
}
