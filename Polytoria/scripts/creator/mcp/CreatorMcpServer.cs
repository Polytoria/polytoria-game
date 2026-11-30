using Polytoria.Datamodel.Creator;
using Polytoria.Shared;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace Polytoria.Creator.Mcp;

public sealed class CreatorMcpServer
{
	public const int Port = 24221;
	private const int MaximumRequestBytes = 2 * 1024 * 1024;
	private const int MaximumFileBytes = 1024 * 1024;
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
			PT.Print($"-- Creator MCP server started at http://127.0.0.1:{Port}/mcp --");
		}
		catch (Exception ex)
		{
			PT.PrintErr("Could not start Creator MCP server: ", ex);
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

			byte[] body = await ReadRequestBodyAsync(context.Request);
			using JsonDocument document = JsonDocument.Parse(body);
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

			string method = methodElement.GetString()!;
			switch (method)
			{
				case "initialize":
					await WriteInitializeAsync(context, id);
					break;
				case "ping":
					await WriteEmptyResultAsync(context, id);
					break;
				case "tools/list":
					await WriteToolListAsync(context, id);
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
			PT.PrintErr("Creator MCP request failed: ", ex);
			await WriteErrorAsync(context, null, -32603, "Internal error");
		}
	}

	private static async Task<byte[]> ReadRequestBodyAsync(HttpListenerRequest request)
	{
		using MemoryStream buffer = new();
		byte[] chunk = new byte[8192];
		int read;
		while ((read = await request.InputStream.ReadAsync(chunk.AsMemory())) > 0)
		{
			if (buffer.Length + read > MaximumRequestBytes) throw new InvalidDataException("Request body is too large");
			buffer.Write(chunk, 0, read);
		}
		return buffer.ToArray();
	}

	private static Task WriteInitializeAsync(HttpListenerContext context, JsonElement id)
	{
		return WriteResponseAsync(context, id, "result", writer =>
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
			writer.WriteString("name", "polytoria-creator");
			writer.WriteString("version", "1.0.0");
			writer.WriteEndObject();
			writer.WriteEndObject();
		});
	}

	private static Task WriteEmptyResultAsync(HttpListenerContext context, JsonElement id)
	{
		return WriteResponseAsync(context, id, "result", writer =>
		{
			writer.WriteStartObject();
			writer.WriteEndObject();
		});
	}

	private static Task WriteToolListAsync(HttpListenerContext context, JsonElement id)
	{
		return WriteResponseAsync(context, id, "result", writer =>
		{
			writer.WriteStartObject();
			writer.WritePropertyName("tools");
			writer.WriteStartArray();
			WriteTool(writer, "get_project_info", "Get the open project and world information.", []);
			WriteTool(writer, "list_project_files", "List project files relative to the project root.", []);
			WriteTool(writer, "read_project_file", "Read a UTF-8 project file.", [("path", "string", "Project-relative file path.")]);
			WriteTool(writer, "write_project_file", "Write a UTF-8 project file.", [("path", "string", "Project-relative file path."), ("content", "string", "Complete file content.")]);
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
		foreach ((string propertyName, _, _) in properties) writer.WriteStringValue(propertyName);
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
		JsonElement arguments = parameters.TryGetProperty("arguments", out JsonElement args) ? args : default;
		try
		{
			CreatorSession session = GetCurrentSession();
			string result = name switch
			{
				"get_project_info" => GetProjectInfo(session),
				"list_project_files" => ListProjectFiles(session),
				"read_project_file" => await ReadProjectFileAsync(session, GetStringArgument(arguments, "path")),
				"write_project_file" => await WriteProjectFileAsync(session, GetStringArgument(arguments, "path"), GetStringArgument(arguments, "content")),
				_ => throw new KeyNotFoundException("Unknown tool: " + name)
			};
			await WriteToolResultAsync(context, id, result, false);
		}
		catch (Exception ex) when (ex is KeyNotFoundException or ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException)
		{
			await WriteToolResultAsync(context, id, ex.Message, true);
		}
	}

	private static CreatorSession GetCurrentSession()
	{
		return CreatorService.CurrentSession ?? CreatorService.Sessions.LastOrDefault() ?? throw new InvalidOperationException("Open a project in Polytoria Creator before using MCP tools.");
	}

	private static string GetProjectInfo(CreatorSession session)
	{
		return $"Project root: {session.ProjectFolderPath}\nProject file: {session.ProjectFilePath}\nMain world: {session.Metadata.MainWorld}\nOpen worlds: {session.OpenedWorlds.Count}";
	}

	private static string ListProjectFiles(CreatorSession session)
	{
		string[] files = EnumerateProjectFiles(session.ProjectFolderPath)
			.Take(500)
			.Select(path => Path.GetRelativePath(session.ProjectFolderPath, path).Replace(Path.DirectorySeparatorChar, '/'))
			.ToArray();
		return string.Join("\n", files);
	}

	private static IEnumerable<string> EnumerateProjectFiles(string directory)
	{
		foreach (string file in Directory.EnumerateFiles(directory))
		{
			if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0) yield return file;
		}
		foreach (string subdirectory in Directory.EnumerateDirectories(directory))
		{
			string name = Path.GetFileName(subdirectory);
			if (name is ".poly" or ".git" or "bin" or "obj" || (File.GetAttributes(subdirectory) & FileAttributes.ReparsePoint) != 0) continue;
			foreach (string file in EnumerateProjectFiles(subdirectory)) yield return file;
		}
	}

	private static async Task<string> ReadProjectFileAsync(CreatorSession session, string relativePath)
	{
		string path = ResolveProjectPath(session, relativePath);
		FileInfo info = new(path);
		if (!info.Exists) throw new FileNotFoundException("Project file not found", relativePath);
		if (info.Length > MaximumFileBytes) throw new InvalidOperationException("Files larger than 1 MiB cannot be read through MCP.");
		return await File.ReadAllTextAsync(path, Encoding.UTF8);
	}

	private static async Task<string> WriteProjectFileAsync(CreatorSession session, string relativePath, string content)
	{
		if (Encoding.UTF8.GetByteCount(content) > MaximumFileBytes) throw new InvalidOperationException("Files larger than 1 MiB cannot be written through MCP.");
		string path = ResolveProjectPath(session, relativePath);
		string? directory = Path.GetDirectoryName(path);
		if (directory == null) throw new ArgumentException("Invalid project path.");
		Directory.CreateDirectory(directory);
		await File.WriteAllTextAsync(path, content, new UTF8Encoding(false));
		session.QueueRescanFolder();
		return "Wrote project file: " + relativePath;
	}

	private static string ResolveProjectPath(CreatorSession session, string relativePath)
	{
		if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath)) throw new ArgumentException("A project-relative file path is required.");
		string root = Path.GetFullPath(session.ProjectFolderPath);
		string target = Path.GetFullPath(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar)));
		string relative = Path.GetRelativePath(root, target);
		if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relative)) throw new ArgumentException("The path must remain inside the project root.");

		string current = root;
		foreach (string segment in relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
		{
			current = Path.Combine(current, segment);
			if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new ArgumentException("Paths through symbolic links are not allowed.");
		}
		return target;
	}

	private static string GetStringArgument(JsonElement arguments, string name)
	{
		if (arguments.ValueKind != JsonValueKind.Object || !arguments.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.String) throw new ArgumentException($"Tool argument '{name}' must be a string.");
		return value.GetString()!;
	}

	private static Task WriteToolResultAsync(HttpListenerContext context, JsonElement id, string text, bool isError)
	{
		return WriteResponseAsync(context, id, "result", writer =>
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

	private static async Task WriteResponseAsync(HttpListenerContext context, JsonElement? id, string payloadName, Action<Utf8JsonWriter> writePayload)
	{
		using MemoryStream buffer = new();
		using (Utf8JsonWriter writer = new(buffer))
		{
			writer.WriteStartObject();
			writer.WriteString("jsonrpc", "2.0");
			writer.WritePropertyName("id");
			if (id.HasValue) id.Value.WriteTo(writer);
			else writer.WriteNullValue();
			writer.WritePropertyName(payloadName);
			writePayload(writer);
			writer.WriteEndObject();
		}
		byte[] response = buffer.ToArray();
		context.Response.StatusCode = (int)HttpStatusCode.OK;
		context.Response.ContentType = "application/json; charset=utf-8";
		context.Response.ContentLength64 = response.Length;
		await context.Response.OutputStream.WriteAsync(response);
		context.Response.Close();
	}
}
