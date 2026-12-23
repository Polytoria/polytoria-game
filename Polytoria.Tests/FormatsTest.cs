// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Datamodel;
using Polytoria.Formats;
using Polytoria.Shared;
using Polytoria.Utils.Compression;
using Polytoria.Utils.DTOs;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using static Polytoria.Formats.PolyFormat;

namespace Polytoria.Tests;

public class FormatsTest() : WorldTest(rooted: true)
{

	private static string ObjectJson(string name, string className, string properties = "", string children = "", string extra = "", string? id = null)
	{
		return $$"""{ "Name": "{{name}}", "ClassName": "{{className}}", "ID": "{{id ?? name + "-id"}}", "Properties": { {{properties}} }, "Children": [{{children}}] {{extra}} }""";
	}

	private static byte[] ModelFile(string root)
	{
		return Encoding.UTF8.GetBytes($$"""{ "Version": "", "FileType": 1, "Objects": [{{root}}], "NonInstanceObjects": [] }""");
	}

	/// <summary>
	/// Loads a world file with the given objects in ServerHidden
	/// </summary>
	private void LoadObjects(string objects, string version = "")
	{
		LoadWorld(World, Encoding.UTF8.GetBytes($$"""
			{
				"Version": "{{version}}",
				"FileType": 0,
				"Objects": [{{ObjectJson("World", "World", children: ObjectJson("ServerHidden", "ServerHidden", children: objects))}}],
				"NonInstanceObjects": []
			}
			"""));
	}

	private T Find<T>(params string[] path) where T : Instance
	{
		return Assert.IsType<T>(path.Aggregate(World.FindChild("ServerHidden"), (parent, name) => parent?.FindChild(name)));
	}

	/// <summary>
	/// Default values are only applied when nodes are in use, so objects start out as not archivable here
	/// </summary>
	private void MakeArchivable(Instance target)
	{
		foreach (Instance instance in (Instance[])[World, World.FindChild("ServerHidden")!, target, .. target.GetDescendants()])
		{
			instance.Archivable = true;
		}
	}

	/// <summary>
	/// Adds a model file whose root links to the file itself, as the creator saves them
	/// </summary>
	private string AddModelFile(string name, string children)
	{
		string path = name + ".model";
		World.IO.WriteBytesToPath(path, []);
		string id = World.IO.GetIDFromPath(path);
		World.IO.WriteBytesToPath(path, ModelFile(ObjectJson(name, "Folder", children: children, extra: $", \"LinkedModel\": \"{id}\"")));
		return id;
	}

	private static void AssertSameRotation(Quaternion expected, Quaternion actual)
	{
		Assert.True(Math.Abs(expected.Dot(actual)) > 0.99999f, $"{expected} != {actual}");
	}

	[Theory]
	[InlineData(0, 0, 0, 1)]
	[InlineData(0, 0.70710677f, 0, 0.70710677f)]
	[InlineData(0.25881905f, 0, 0, 0.9659258f)]
	[InlineData(1, 0, 0, 0)]
	[InlineData(0, 0, -1, 0)]
	[InlineData(-0.5f, 0.5f, -0.5f, -0.5f)]
	// Slightly longer than 1, as accumulated rotations are
	[InlineData(0, 0.70712f, 0, 0.70712f)]
	public void Quaternion_RoundTrips(float x, float y, float z, float w)
	{
		Quaternion rotation = new(x, y, z, w);

		AssertSameRotation(rotation, UnitQuaternionDto.FromString(UnitQuaternionDto.ToString(rotation)));
		AssertSameRotation(rotation, new VariantDto(Variant.From(rotation)).ToVariant().AsQuaternion());

		PolyObject obj = new() { Properties = { ["Plain"] = rotation, ["Variant"] = Variant.From(rotation) } };
		PolyRootData data = ReadRootDataBytes(SerializeRootData(new() { Objects = [obj], NonInstanceObjects = [] }));
		Dictionary<string, object?> saved = data.Objects[0].Properties;

		AssertSameRotation(rotation, (Quaternion)DeserializePropValue(saved["Plain"], typeof(Quaternion))!);
		AssertSameRotation(rotation, ((Variant)DeserializePropValue(saved["Variant"], typeof(Variant))!).AsQuaternion());
	}

	[Theory]
	// Identity and 90 degrees around Y as 2.0.26 wrote them
	[InlineData("2.0.26", "9223512776490680319", 0, 0, 0, 1)]
	[InlineData("2.0.26+dev", "9223612290882919042", 0, 0.70710677f, 0, 0.70710677f)]
	// Identity as later versions write it
	[InlineData("2.0.27", "13835058055282163712", 0, 0, 0, 1)]
	[InlineData("2.0.29+dev", "13835058055282163712", 0, 0, 0, 1)]
	[InlineData("", "13835058055282163712", 0, 0, 0, 1)]
	public void LoadWorld_ReadsQuaternionLayoutOfFileVersion(string version, string packed, float x, float y, float z, float w)
	{
		LoadObjects(
			ObjectJson("Plain", "QuaternionValue", $"\"Value\": [{packed}]") + "," +
			ObjectJson("Variant", "VariantValue", $"\"Value\": [15, [{packed}]]"),
			version);

		AssertSameRotation(new(x, y, z, w), Find<QuaternionValue>("Plain").Value);
		AssertSameRotation(new(x, y, z, w), Find<VariantValue>("Variant").Value.AsQuaternion());
	}

	[Fact]
	public void LoadWorld_SkipsUnreadableProperty()
	{
		LoadObjects(
			ObjectJson("Broken", "Vector3Value", """ "Value": [1, "x"], "Tags": ["kept"] """) + "," +
			ObjectJson("After", "StringValue", """ "Value": "loaded" """));

		Assert.Equal(["kept"], Find<Vector3Value>("Broken").Tags);
		Assert.Equal("loaded", Find<StringValue>("After").Value);
	}

	[Fact]
	public void DeserializePropValue_ReadsSavedValues()
	{
		Dictionary<string, object?> props = ReadRootDataBytes(ModelFile(ObjectJson("Values", "Part", """
			"Nothing": null, "Color": "ff0000ff", "Vector2": [1, 2.5], "Vector3": [1, 2, -3],
			"EnumNumber": 2, "EnumName": "sphere", "EnumUnknown": 999, "Float": "NaN", "Strings": ["a", "b"]
			"""))).Objects[0].Properties;

		Assert.Null(DeserializePropValue(props["Nothing"], typeof(string)));
		Assert.Equal(Colors.Red, DeserializePropValue(props["Color"], typeof(Color)));
		Assert.Equal(new Vector2(1, 2.5f), DeserializePropValue(props["Vector2"], typeof(Vector2)));
		Assert.Equal(new Vector3(1, 2, -3), DeserializePropValue(props["Vector3"], typeof(Vector3)));
		Assert.Equal((Part.ShapeEnum)2, DeserializePropValue(props["EnumNumber"], typeof(Part.ShapeEnum)));
		Assert.Equal(Part.ShapeEnum.Sphere, DeserializePropValue(props["EnumName"], typeof(Part.ShapeEnum)));
		Assert.Null(DeserializePropValue(props["EnumUnknown"], typeof(Part.ShapeEnum)));
		Assert.Equal(float.NaN, DeserializePropValue(props["Float"], typeof(float)));
		Assert.Equal(new[] { "a", "b" }, DeserializePropValue(props["Strings"], typeof(string[])));
	}

	[Fact]
	public void LinkedModel_IsReadOncePerLoad()
	{
		string inner = AddModelFile("Inner", ObjectJson("Leaf", "StringValue"));
		string outer = AddModelFile("Outer", ObjectJson("Inner", "Folder", extra: $", \"LinkedModel\": \"{inner}\""));

		PolyLoadContext context = new() { Root = World };
		PolyObject linked = new() { Name = "Outer", ClassName = "Folder", ID = "linked", LinkedModel = outer };

		Assert.NotNull(FromPolyObject(linked, context, World.FindChild("ServerHidden")));
		Assert.Equal([outer, inner], context.LoadedModel.Keys);

		// The second instance does not need the files any more
		World.IO.WriteTextToPath("Inner.model", "changed");
		World.IO.WriteTextToPath("Outer.model", "changed");
		Assert.NotNull(FromPolyObject(linked, context, World.FindChild("Hidden")));
		Assert.NotNull(World.FindChild("Hidden")!.FindChild("Outer")?.FindChild("Inner")?.FindChild("Leaf"));
	}

	/// <summary>
	/// An instance of the linked model House { Label, Door { Label } } with editable children
	/// </summary>
	private string HouseJson(string overrides = "")
	{
		string door = ObjectJson("Door", "Folder", children: ObjectJson("Label", "StringValue", """ "Value": "door" """, id: "door-label-id"));
		string id = AddModelFile("House", ObjectJson("Label", "StringValue", """ "Value": "house" """) + "," + door);

		return ObjectJson("House", "Folder", """ "EditableChildren": true """, overrides, $", \"LinkedModel\": \"{id}\"");
	}

	private void LoadHouse(string overrides = "")
	{
		LoadObjects(HouseJson(overrides));
	}

	[Fact]
	public void EditableModel_KeepsEditsOfDirectChildren()
	{
		LoadHouse();
		Find<StringValue>("House", "Label").Value = "edited";
		World.New<StringValue>(Find<Folder>("House")).Name = "Added";
		MakeArchivable(Find<Folder>("House"));

		byte[] saved = SerializeRootData(SavePlace(World));
		Find<Folder>("House").Delete();
		LoadWorld(World, saved);

		Assert.Equal("edited", Find<StringValue>("House", "Label").Value);
		Assert.Equal("door", Find<StringValue>("House", "Door", "Label").Value);
		Find<StringValue>("House", "Added");
		Assert.Equal(3, Find<Folder>("House").GetChildren().Length);
	}

	[Fact]
	public void LinkedModel_CanHoldTwoCopiesOfAnotherModel()
	{
		string copies = HouseJson() + "," + HouseJson().Replace("\"Name\": \"House\"", "\"Name\": \"Second\"").Replace("House-id", "Second-id");
		string street = AddModelFile("Street", copies);
		LoadObjects(ObjectJson("Street", "Folder", extra: $", \"LinkedModel\": \"{street}\"") + "," + ObjectJson("After", "StringValue"));

		Assert.Equal("door", Find<StringValue>("Street", "House", "Door", "Label").Value);
		Assert.Equal("door", Find<StringValue>("Street", "Second", "Door", "Label").Value);
		Find<StringValue>("After");
	}

	[Fact]
	public void InjectModelData_KeepsReferencesToAndFromRoot()
	{
		byte[] model = ModelFile(ObjectJson("Root", "InstanceValue", """ "Value": "Target-id" """,
			ObjectJson("Target", "Folder") + "," +
			ObjectJson("Folder", "Folder", children: ObjectJson("Back", "InstanceValue", """ "Value": "Root-id" """))));

		InstanceValue copy = Assert.IsType<InstanceValue>(LoadModel(World, model, World.FindChild("ServerHidden")));
		Instance? oldTarget = copy.Value;

		InjectModelData(ReadRootDataBytes(model), copy);

		Assert.NotSame(oldTarget, copy.Value);
		Assert.Same(copy.FindChild("Target"), copy.Value);
		Assert.Same(copy, Find<InstanceValue>("Root", "Folder", "Back").Value);

		// A target the user picked for this copy stays
		copy.Value = World.New<Folder>(World.FindChild("Hidden"));
		Instance picked = copy.Value;
		InjectModelData(ReadRootDataBytes(model), copy);
		Assert.Same(picked, copy.Value);
	}

	[Fact]
	public void InjectModelData_WithoutRootObjectKeepsChildren()
	{
		LoadHouse();
		InjectModelData(new() { FileType = PolyFileType.Model, Objects = [null!], NonInstanceObjects = [] }, Find<Folder>("House"));
		Find<StringValue>("House", "Label");
	}

	[Fact]
	public void ToPolyObject_LeavesOutDefaultValues()
	{
		Folder folder = World.New<Folder>(World.FindChild("ServerHidden"));
		folder.Archivable = true;
		Assert.DoesNotContain(nameof(Instance.EditableChildren), ToPolyObject(folder, new())!.Properties.Keys);

		folder.EditableChildren = true;
		Assert.Equal(true, ToPolyObject(folder, new())!.Properties[nameof(Instance.EditableChildren)]);

		folder.Archivable = false;
		Assert.Null(ToPolyObject(folder, new()));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void SaveModelToFile_KeepsCompressionOfExistingFile(bool compressed)
	{
		string path = Path.GetTempFileName();
		try
		{
			File.WriteAllBytes(path, compressed ? ZstdCompressionUtils.Compress("{}"u8.ToArray()) : "{}"u8.ToArray());
			Folder folder = World.New<Folder>(World.FindChild("ServerHidden"));
			folder.Archivable = true;
			PolyRootData data = SaveModel(folder);
			SaveModelToFile(data, path);

			byte[] written = File.ReadAllBytes(path);
			Assert.Equal(!compressed, written[0] == (byte)'{');
			Assert.Equal(SerializeRootData(data), compressed ? ZstdCompressionUtils.Decompress(written) : written);
		}
		finally
		{
			File.Delete(path);
		}
	}

	[Fact]
	public void ParseContent_KeepsReadingAfterUnknownEnumIndex()
	{
		XmlFormat.GameItem chair = XmlFormat.ParseContent("""
			<?xml version="1.0" encoding="utf-8"?>
			<model version="1">
			  <Item class="Model">
			    <Properties><string name="name">Chair</string></Properties>
			    <Item class="Part">
			      <Properties>
			        <string name="name">Seat</string>
			        <int name="shape">99</int>
			        <int name="material">-1</int>
			        <boolean name="anchored">true</boolean>
			        <vector3 name="size"><X>1E+01</X><Y>-2.5e-1</Y><Z>3.5</Z></vector3>
			      </Properties>
			    </Item>
			    <Item class="Part">
			      <Properties><string name="name">Leg</string><int name="shape">2</int></Properties>
			    </Item>
			  </Item>
			</model>
			""");
		Dictionary<string, object> seat = chair.Children[0].Properties.ToDictionary(p => p.Property.Name, p => p.Value);
		Dictionary<string, object> leg = chair.Children[1].Properties.ToDictionary(p => p.Property.Name, p => p.Value);

		Assert.Equal("Chair", chair.Name);
		Assert.Equal(["Anchored", "Size"], seat.Keys);
		Assert.Equal(true, seat["Anchored"]);
		Assert.Equal(new Vector3(10, -0.25f, 3.5f), seat["Size"]);
		Assert.Equal(Part.ShapeEnum.Cylinder, leg["Shape"]);
	}

	private static byte[] Zip(params (string Name, byte[] Content)[] files)
	{
		using MemoryStream stream = new();
		using (ZipArchive archive = new(stream, ZipArchiveMode.Create, true))
		{
			foreach ((string name, byte[] content) in files)
			{
				using Stream entry = archive.CreateEntry(name).Open();
				entry.Write(content);
			}
		}
		return stream.ToArray();
	}

	[Fact]
	public async Task LoadModelBytes_ReadsPackedModel()
	{
		byte[] script = "print(1)"u8.ToArray();
		byte[] data = Zip(
			("scripts/a.luau", script),
			("model.ptmodel", ZstdCompressionUtils.Compress(ModelFile(ObjectJson("Lamp", "Folder", children: ObjectJson("Bulb", "StringValue"))))),
			("index.json", """{ "file": "scripts/a.luau" }"""u8.ToArray()));

		Instance? lamp = await DatamodelLoader.LoadModelBytes(World, data, World.FindChild("ServerHidden"), "Ignored");

		Assert.Equal("Lamp", lamp?.Name);
		Assert.NotNull(lamp?.FindChild("Bulb"));
		Assert.Equal(script, World.IO.ReadBytesFromPath(Globals.ToolboxFolderName + "/Lamp/scripts/a.luau"));
	}

	[Fact]
	public async Task LoadModelBytes_HandlesMissingAndInvalidData()
	{
		Assert.Null(await DatamodelLoader.LoadModelBytes(World, []));
		Assert.Null(await DatamodelLoader.LoadModelBytes(World, Zip(("other.txt", [1]))));
		await Assert.ThrowsAsync<InvalidDataException>(() => DatamodelLoader.LoadModelBytes(World, "not a zip"u8.ToArray()));
	}

	[Theory]
	[InlineData(0)]
	[InlineData(5000)]
	[InlineData(1_000_000_000)]
	public void ReadModelData_ToleratesWrongDeclaredLength(int extraLength)
	{
		byte[] content = new byte[3000];
		new Random(1).NextBytes(content);
		byte[] data = Zip(("model.ptmodel", ModelFile(ObjectJson("Lamp", "Folder"))), ("empty.txt", []), ("asset.txt", content));

		// The central directory comes last and holds the uncompressed size 22 bytes before the name
		int nameOffset = data.AsSpan().LastIndexOf("asset.txt"u8);
		BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(nameOffset - 22), content.Length + extraLength);

		long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
		Dictionary<string, byte[]> files = PackedFormat.ReadModelData(data)!.Value.FileContents!;
		Assert.True(GC.GetAllocatedBytesForCurrentThread() - allocatedBefore < 50_000_000);
		Assert.Equal(["model.ptmodel", "empty.txt", "asset.txt"], files.Keys);
		Assert.Empty(files["empty.txt"]);
		Assert.Equal(content, files["asset.txt"]);
	}
}
