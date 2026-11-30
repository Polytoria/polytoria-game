using Godot;
using Polytoria.Attributes;
using Polytoria.Datamodel;
using Polytoria.Datamodel.Creator;
using Polytoria.DocsGen;
using Polytoria.Shared;
using System;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace Polytoria.Creator.Mcp;

public sealed class CreatorGameMcpServer
{
	public const int Port = 24222;
	private const int MaximumRequestBytes = 1024 * 1024;
	private readonly HttpListener _listener = new();
	private bool _started;

	public void Start()
	{
		if (_started) return;
		try
		{
			_listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
			_listener.Start();
			_started = true;
			_ = AcceptRequestsAsync();
			PT.Print($"-- Creator game MCP server started at http://127.0.0.1:{Port}/mcp --");
		}
		catch (Exception ex)
		{
			PT.PrintErr("Could not start Creator game MCP server: ", ex);
			_listener.Close();
		}
	}

	public void Stop()
	{
		if (!_started) return;
		_started = false;
		_listener.Stop();
		_listener.Close();
	}

	private async Task AcceptRequestsAsync()
	{
		while (_started)
		{
			HttpListenerContext context;
			try
			{
				context = await _listener.GetContextAsync();
			}
			catch (HttpListenerException) when (!_started)
			{
				break;
			}
			catch (ObjectDisposedException) when (!_started)
			{
				break;
			}
			_ = HandleRequestAsync(context);
		}
	}

	private async Task HandleRequestAsync(HttpListenerContext context)
	{
		try
		{
			if (context.Request.Url?.AbsolutePath != "/mcp" || context.Request.HttpMethod != "POST")
			{
				context.Response.StatusCode = (int)HttpStatusCode.NotFound;
				context.Response.Close();
				return;
			}
			if (context.Request.Url.Host != "127.0.0.1" || context.Request.Headers["Origin"] != null)
			{
				context.Response.StatusCode = (int)HttpStatusCode.Forbidden;
				context.Response.Close();
				return;
			}
			if (context.Request.ContentLength64 > MaximumRequestBytes)
			{
				context.Response.StatusCode = (int)HttpStatusCode.PayloadTooLarge;
				context.Response.Close();
				return;
			}

			using MemoryStream input = new();
			byte[] chunk = new byte[8192];
			int read;
			while ((read = await context.Request.InputStream.ReadAsync(chunk.AsMemory())) > 0)
			{
				if (input.Length + read > MaximumRequestBytes) throw new InvalidDataException("Request body is too large.");
				input.Write(chunk, 0, read);
			}

			using JsonDocument document = JsonDocument.Parse(input.ToArray());
			JsonElement root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("method", out JsonElement methodElement) || methodElement.ValueKind != JsonValueKind.String)
			{
				await WriteErrorAsync(context, null, -32600, "Invalid Request");
				return;
			}
			if (!root.TryGetProperty("id", out JsonElement id))
			{
				context.Response.StatusCode = (int)HttpStatusCode.Accepted;
				context.Response.Close();
				return;
			}

			switch (methodElement.GetString())
			{
				case "initialize":
					await WriteInitializeAsync(context, id);
					break;
				case "ping":
					await WriteResultAsync(context, id, writer => { writer.WriteStartObject(); writer.WriteEndObject(); });
					break;
				case "tools/list":
					await WriteToolsAsync(context, id);
					break;
				case "tools/call":
					await CallToolAsync(context, id, root);
					break;
				default:
					await WriteErrorAsync(context, id, -32601, "Method not found");
					break;
			}
		}
		catch (JsonException)
		{
			await WriteErrorAsync(context, null, -32700, "Parse error");
		}
		catch (Exception ex)
		{
			PT.PrintErr("Creator game MCP request failed: ", ex);
			await WriteErrorAsync(context, null, -32603, "Internal error");
		}
	}

	private static Task WriteInitializeAsync(HttpListenerContext context, JsonElement id)
	{
		return WriteResultAsync(context, id, writer =>
		{
			writer.WriteStartObject();
			writer.WriteString("protocolVersion", "2025-03-26");
			writer.WritePropertyName("capabilities");
			writer.WriteStartObject();
			writer.WritePropertyName("tools");
			writer.WriteStartObject();
			writer.WriteEndObject();
			writer.WriteEndObject();
			writer.WritePropertyName("serverInfo");
			writer.WriteStartObject();
			writer.WriteString("name", "polytoria-creator-game");
			writer.WriteString("version", "1.0.0");
			writer.WriteEndObject();
			writer.WriteEndObject();
		});
	}

	private static Task WriteToolsAsync(HttpListenerContext context, JsonElement id)
	{
		return WriteResultAsync(context, id, writer =>
		{
			writer.WriteStartObject();
			writer.WritePropertyName("tools");
			writer.WriteStartArray();
			WriteTool(writer, "get_game_tree", "Read the currently open game's instance tree.", []);
			WriteTool(writer, "create_game_instance", "Create an instance of an instantiable Polytoria class under a parent path. The default parent is Environment.", [("className", "string", "Polytoria class name."), ("parentPath", "string", "Optional path from the game root to the parent.")]);
			WriteTool(writer, "set_game_property", "Set an editable property on an instance in the open game.", [("instancePath", "string", "Path from the game root to the target instance."), ("property", "string", "Editable property name."), ("value", "string", "Property value as JSON, such as a string, number, boolean, or object." )]);
			WriteTool(writer, "delete_game_instance", "Delete an instance from the open game. The game root and built-in services cannot be deleted.", [("instancePath", "string", "Path from the game root to the instance." )]);
			WriteTool(writer, "search_api_docs", "Search the API reference generated from Polytoria's script-exposed classes, services, properties, events, and methods.", [("query", "string", "Class, service, property, event, or method name to search for." )]);
			writer.WriteEndArray();
			writer.WriteEndObject();
		});
	}

	private static void WriteTool(Utf8JsonWriter writer, string name, string description, (string Name, string Type, string Description)[] properties)
	{
		writer.WriteStartObject();
		writer.WriteString("name", name);
		writer.WriteString("description", description);
		writer.WritePropertyName("inputSchema");
		writer.WriteStartObject();
		writer.WriteString("type", "object");
		writer.WritePropertyName("properties");
		writer.WriteStartObject();
		foreach ((string propertyName, string type, string propertyDescription) in properties)
		{
			writer.WritePropertyName(propertyName);
			writer.WriteStartObject();
			writer.WriteString("type", type);
			writer.WriteString("description", propertyDescription);
			writer.WriteEndObject();
		}
		writer.WriteEndObject();
		writer.WritePropertyName("required");
		writer.WriteStartArray();
		foreach ((string propertyName, _, _) in properties)
		{
			if (propertyName != "parentPath") writer.WriteStringValue(propertyName);
		}
		writer.WriteEndArray();
		writer.WriteBoolean("additionalProperties", false);
		writer.WriteEndObject();
		writer.WriteEndObject();
	}

	private async Task CallToolAsync(HttpListenerContext context, JsonElement id, JsonElement request)
	{
		if (!request.TryGetProperty("params", out JsonElement parameters) || parameters.ValueKind != JsonValueKind.Object || !parameters.TryGetProperty("name", out JsonElement nameElement) || nameElement.ValueKind != JsonValueKind.String)
		{
			await WriteErrorAsync(context, id, -32602, "Invalid params");
			return;
		}

		string name = nameElement.GetString()!;
		JsonElement args = parameters.TryGetProperty("arguments", out JsonElement arguments) ? arguments : default;
		try
		{
			string result = name switch
			{
				"get_game_tree" => await OnMainThreadAsync(GetGameTree),
				"create_game_instance" => await OnMainThreadAsync(() => CreateGameInstance(GetString(args, "className"), GetOptionalString(args, "parentPath"))),
				"set_game_property" => await OnMainThreadAsync(() => SetGameProperty(GetString(args, "instancePath"), GetString(args, "property"), GetString(args, "value"))),
				"delete_game_instance" => await OnMainThreadAsync(() => DeleteGameInstance(GetString(args, "instancePath"))),
				"search_api_docs" => await OnMainThreadAsync(() => SearchApiDocs(GetString(args, "query"))),
				_ => throw new ArgumentException("Unknown tool: " + name)
			};
			await WriteToolResultAsync(context, id, result, false);
		}
		catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException or UnauthorizedAccessException or JsonException)
		{
			await WriteToolResultAsync(context, id, ex.Message, true);
		}
	}

	private static Task<T> OnMainThreadAsync<T>(Func<T> action)
	{
		TaskCompletionSource<T> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
		PT.CallOnMainThread(() =>
		{
			try
			{
				completion.TrySetResult(action());
			}
			catch (Exception ex)
			{
				completion.TrySetException(ex);
			}
		});
		return completion.Task;
	}

	private static string GetGameTree()
	{
		World world = World.Current ?? throw new InvalidOperationException("Open a game in Creator first.");
		return string.Join("\n", new[] { FormatInstance(world, "") }.Concat(world.GetDescendants().Select(instance => FormatInstance(instance, GetInstancePath(instance, world))));
	}

	private static string FormatInstance(Instance instance, string path)
	{
		return $"{(path.Length == 0 ? "world" : path)} [{instance.ClassName}]";
	}

	private static string GetInstancePath(Instance instance, World world)
	{
		System.Collections.Generic.List<string> names = [];
		Instance? current = instance;
		while (current != null && current != world)
		{
			names.Add(current.Name);
			current = current.Parent;
		}
		if (current != world) throw new InvalidOperationException("Instance is outside the current game.");
		names.Reverse();
		return string.Join(".", names);
	}

	private static Instance ResolveInstance(World world, string path)
	{
		if (string.IsNullOrWhiteSpace(path)) return world;
		Instance? instance = world.FindDescendant(path);
		return instance ?? throw new KeyNotFoundException("Instance path not found: " + path);
	}

	private static string CreateGameInstance(string className, string? parentPath)
	{
		World world = World.Current ?? throw new InvalidOperationException("Open a game in Creator first.");
		Instance parent = string.IsNullOrWhiteSpace(parentPath) ? world.Environment : ResolveInstance(world, parentPath);
		Instance created = parent.New(className) as Instance ?? throw new InvalidOperationException($"'{className}' is not an instantiable Polytoria instance class.");
		return $"Created {created.ClassName} at {GetInstancePath(created, world)}";
	}

	private static string SetGameProperty(string instancePath, string propertyName, string rawValue)
	{
		World world = World.Current ?? throw new InvalidOperationException("Open a game in Creator first.");
		Instance instance = ResolveInstance(world, instancePath);
		System.Reflection.PropertyInfo? property = instance.GetType().GetProperty(propertyName);
		if (property == null || property.GetCustomAttributes(typeof(EditableAttribute), true).Length == 0 || property.SetMethod == null || !property.SetMethod.IsPublic)
		{
			throw new ArgumentException("The requested property is not publicly editable.");
		}

		using JsonDocument valueDocument = JsonDocument.Parse(rawValue);
		JsonElement value = valueDocument.RootElement;
		object? converted = ConvertPropertyValue(value, property.PropertyType);
		property.SetValue(instance, converted);
		return $"Set {GetInstancePath(instance, world)}.{propertyName}";
	}

	private static object? ConvertPropertyValue(JsonElement value, Type propertyType)
	{
		Type targetType = Nullable.GetUnderlyingType(propertyType) ?? propertyType;
		if (targetType == typeof(string) && value.ValueKind == JsonValueKind.String) return value.GetString();
		if (targetType == typeof(bool) && value.ValueKind is JsonValueKind.True or JsonValueKind.False) return value.GetBoolean();
		if (targetType.IsEnum && value.ValueKind == JsonValueKind.String) return Enum.Parse(targetType, value.GetString()!, true);
		if (targetType == typeof(int) && value.ValueKind == JsonValueKind.Number) return value.GetInt32();
		if (targetType == typeof(long) && value.ValueKind == JsonValueKind.Number) return value.GetInt64();
		if (targetType == typeof(float) && value.ValueKind == JsonValueKind.Number) return value.GetSingle();
		if (targetType == typeof(double) && value.ValueKind == JsonValueKind.Number) return value.GetDouble();
		if (targetType == typeof(Vector2) && value.ValueKind == JsonValueKind.Object) return new Vector2(ReadNumber(value, "x"), ReadNumber(value, "y"));
		if (targetType == typeof(Vector3) && value.ValueKind == JsonValueKind.Object) return new Vector3(ReadNumber(value, "x"), ReadNumber(value, "y"), ReadNumber(value, "z"));
		if (targetType == typeof(Color) && value.ValueKind == JsonValueKind.Object) return new Color(ReadNumber(value, "r"), ReadNumber(value, "g"), ReadNumber(value, "b"), value.TryGetProperty("a", out JsonElement alpha) ? alpha.GetSingle() : 1f);
		throw new ArgumentException($"Unsupported JSON value for editable property type '{targetType.Name}'.");
	}

	private static float ReadNumber(JsonElement value, string name)
	{
		if (!value.TryGetProperty(name, out JsonElement component) || component.ValueKind != JsonValueKind.Number) throw new ArgumentException($"Expected numeric component '{name}'.");
		return component.GetSingle();
	}

	private static string DeleteGameInstance(string instancePath)
	{
		World world = World.Current ?? throw new InvalidOperationException("Open a game in Creator first.");
		Instance instance = ResolveInstance(world, instancePath);
		if (instance == world || instance.Parent == world) throw new InvalidOperationException("The game root and built-in services cannot be deleted through MCP.");
		string path = GetInstancePath(instance, world);
		instance.Destroy();
		return "Deleted " + path;
	}

	private static string SearchApiDocs(string query)
	{
		if (string.IsNullOrWhiteSpace(query)) throw new ArgumentException("Provide a class, service, property, event, or method name to search for.");
		APIReferenceGenerator.APIReferenceRoot references = APIReferenceGenerator.GenerateReferences();
		var matches = references.Classes
			.Select(apiClass => new { Class = apiClass, Text = JsonSerializer.Serialize(apiClass, new JsonSerializerOptions { IncludeFields = true }) })
			.Where(item => item.Text.Contains(query, StringComparison.OrdinalIgnoreCase))
			.Take(12)
			.Select(item => item.Text)
			.ToArray();
		return matches.Length == 0 ? $"No API documentation matched '{query}'." : string.Join("\n", matches);
	}

	private static string GetString(JsonElement args, string name)
	{
		if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.String) throw new ArgumentException($"Argument '{name}' must be a string.");
		return value.GetString()!;
	}

	private static string? GetOptionalString(JsonElement args, string name)
	{
		return args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
	}

	private static Task WriteToolResultAsync(HttpListenerContext context, JsonElement id, string text, bool isError)
	{
		return WriteResultAsync(context, id, writer =>
		{
			writer.WriteStartObject();
			writer.WritePropertyName("content");
			writer.WriteStartArray();
			writer.WriteStartObject();
			writer.WriteString("type", "text");
			writer.WriteString("text", text);
			writer.WriteEndObject();
			writer.WriteEndArray();
			writer.WriteBoolean("isError", isError);
			writer.WriteEndObject();
		});
	}

	private static Task WriteErrorAsync(HttpListenerContext context, JsonElement? id, int code, string message)
	{
		return WriteResponseAsync(context, id, "error", writer =>
		{
			writer.WriteStartObject();
			writer.WriteNumber("code", code);
			writer.WriteString("message", message);
			writer.WriteEndObject();
		});
	}

	private static Task WriteResultAsync(HttpListenerContext context, JsonElement id, Action<Utf8JsonWriter> writeResult)
	{
		return WriteResponseAsync(context, id, "result", writeResult);
	}

	private static async Task WriteResponseAsync(HttpListenerContext context, JsonElement? id, string property, Action<Utf8JsonWriter> writeValue)
	{
		using MemoryStream output = new();
		using (Utf8JsonWriter writer = new(output))
		{
			writer.WriteStartObject();
			writer.WriteString("jsonrpc", "2.0");
			writer.WritePropertyName("id");
			if (id.HasValue) id.Value.WriteTo(writer);
			else writer.WriteNullValue();
			writer.WritePropertyName(property);
			writeValue(writer);
			writer.WriteEndObject();
		}
		byte[] response = output.ToArray();
		context.Response.StatusCode = (int)HttpStatusCode.OK;
		context.Response.ContentType = "application/json; charset=utf-8";
		context.Response.ContentLength64 = response.Length;
		await context.Response.OutputStream.WriteAsync(response);
		context.Response.Close();
	}
}
