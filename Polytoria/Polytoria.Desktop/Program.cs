using Polytoria.Shared;
using Engine = twodog.Engine;

internal static class Program
{
	[STAThread]
	private static void Main(string[] args)
	{
		Console.WriteLine("Hello! Firing up Godot...");

		using var engine = new Engine("Polytoria", args: EngineLaunchArgs.Resolve(args));
		engine.Start();

		while (engine.Update()) { }

		Console.WriteLine("Shutting down...");
	}
}
