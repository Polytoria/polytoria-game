using Polytoria.Datamodel;
using Polytoria.Shared;

namespace Polytoria.Tests;

/// <summary>
/// Gives every test its own world
/// </summary>
public abstract class WorldTest
{
	protected readonly World World;

	protected WorldTest(bool rooted = false)
	{
		Globals.UseNodes = false;
		World = new();
		if (rooted) World.Root = World;
		World.InitEntry();
		World.Setup();
	}
}
