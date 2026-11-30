using Godot;
using Polytoria.Creator.UI;
using System.Linq;

namespace Polytoria.Creator.Mcp;

public static class CreatorMcpPlugin
{
	private const int MenuItemId = 24222;
	private static bool _installed;

	public static void Install()
	{
		if (_installed || Menu.Singleton == null) return;
		Control menuButtons = Menu.Singleton.GetNode<Control>("Layout/MenuButtons");
		MenuButton? toolsButton = menuButtons.FindChildren("*", "MenuButton", true, false).OfType<MenuButton>().FirstOrDefault(button => button.Text == "Tools");
		if (toolsButton == null) return;

		PopupMenu toolsMenu = toolsButton.GetPopup();
		if (toolsMenu.GetItemIndex(MenuItemId) == -1)
		{
			toolsMenu.AddItem("Polytoria MCP (Built-in)", MenuItemId);
			toolsMenu.IdPressed += id =>
			{
				if (id == MenuItemId) ShowAccessInstructions();
			};
		}
		_installed = true;
	}

	private static void ShowAccessInstructions()
	{
		AcceptDialog dialog = new()
		{
			Title = "Polytoria MCP Server",
			DialogText = "Polytoria MCP is built into Creator and cannot be removed. It runs locally while Creator is open.\n\nProject files and project information\nhttp://127.0.0.1:24221/mcp\n\nLive game editing and Polytoria API documentation\nhttp://127.0.0.1:24222/mcp\n\nAdd the endpoints to your AI client's MCP server settings as HTTP/Streamable HTTP servers. Keep Creator running and open a project/game to use its tools. Both endpoints bind to loopback only."
		};
		Menu.Singleton.AddChild(dialog);
		dialog.PopupCentered();
	}
}
