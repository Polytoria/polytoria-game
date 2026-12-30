using Godot;
using twodog.Testing;
using twodog.Testing.Xunit;

namespace Polytoria.Tests;

[Collection<HeadlessCollection>]
public class BasicTests(HeadlessFixture godot)
{
	[Fact]
	public void MainScene_CanBeInstantiated()
	{
		var mainScene = (string)ProjectSettings.GetSetting("application/run/main_scene", "");
		Assert.SkipWhen(mainScene == "", "No run/main_scene configured in project.godot");
		using var scene = GD.Load<PackedScene>(mainScene);

		Assert.NotNull(scene);
		var wasPaused = godot.Tree.Paused;
		var instance = scene.Instantiate();
		try
		{
			godot.Tree.Root.AddChild(instance);
			Assert.True(instance.IsInsideTree());
			Assert.Same(godot.Tree.Root, instance.GetParent());
		}
		finally
		{
			try { instance.Free(); }
			finally { godot.Tree.Paused = wasPaused; }
		}
	}
}
