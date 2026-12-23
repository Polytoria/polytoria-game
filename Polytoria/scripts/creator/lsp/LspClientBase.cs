using Polytoria.Creator.LSP.Schemas;
using Polytoria.Shared;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Polytoria.Creator.LSP;

public abstract class LspClientBase : IDisposable
{
	private readonly Stream _input;
	private readonly Stream _output;
	private readonly SemaphoreSlim _writeLock = new(1, 1);
	private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pendingRequests = [];
	private int _requestId;
	private readonly Task? _readerTask;
	private readonly CancellationTokenSource _cts = new();
	private volatile bool _isClosed;

	/// <summary>
	/// True once the server has exited or the client is disposed
	/// </summary>
	public bool IsClosed => _isClosed;

	protected LspClientBase(Stream input, Stream output)
	{
		_input = input;
		_output = output;
		_readerTask = Task.Run(ReadMessagesAsync);
	}

#pragma warning disable IL2026 // Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code 
#pragma warning disable IL3050 // Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling. 
	protected async Task<T?> SendRequestAsync<T>(string method, object? parameters = null, CancellationToken cancellationToken = default)
	{
		int id = Interlocked.Increment(ref _requestId);
		TaskCompletionSource<JsonElement> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
		using CancellationTokenSource combined = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _cts.Token);
		_pendingRequests[id] = tcs;

		try
		{
			// The reader fails all requests it knows of when it ends, but not the ones added later
			if (_isClosed) throw CreateClosedException();

			LspRequest request = new() { Id = id, Method = method, Params = parameters };
			await WriteMessageAsync(request, combined.Token);

			// Long completion lists are not parsed on the thread of the caller
			JsonElement result = await tcs.Task.WaitAsync(combined.Token).ConfigureAwait(false);

			return result.Deserialize<T>(LspJsonContext.Default.Options);
		}
		finally
		{
			_pendingRequests.TryRemove(id, out _);
		}
	}

	protected async Task SendNotificationAsync(string method, object? parameters = null)
	{
		LspNotification notification = new() { Method = method, Params = parameters };
		try
		{
			await WriteMessageAsync(notification, CancellationToken.None);
		}
		catch (IOException ex)
		{
			// The server has just exited, nobody waits for an answer
			PT.PrintErr($"LSP write error: {ex.Message}");
		}
	}

	protected async Task WriteMessageAsync(object message, CancellationToken cancellationToken)
	{
		await _writeLock.WaitAsync(cancellationToken);
		try
		{
			byte[] content = JsonSerializer.SerializeToUtf8Bytes(message, LspJsonContext.Default.Options);
			byte[] header = Encoding.ASCII.GetBytes($"Content-Length: {content.Length}\r\n\r\n");

			// Not cancellable, the server could not read anything after half a message
			await _output.WriteAsync(header, CancellationToken.None);
			await _output.WriteAsync(content, CancellationToken.None);
			await _output.FlushAsync(CancellationToken.None);
		}
		finally
		{
			_writeLock.Release();
		}
	}
#pragma warning restore IL3050 // Calling members annotated with 'RequiresDynamicCodeAttribute' may break functionality when AOT compiling. 
#pragma warning restore IL2026 // Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code 

	private async Task ReadMessagesAsync()
	{
		byte[] headerBuffer = new byte[1024];
		byte[] contentBuffer = new byte[65536];

		try
		{
			while (!_cts.Token.IsCancellationRequested)
			{
				int contentLength = await ReadHeaderAsync(headerBuffer);
				if (contentLength <= 0) break;

				if (contentLength > contentBuffer.Length)
					contentBuffer = new byte[contentLength];

				int bytesRead = 0;
				while (bytesRead < contentLength)
				{
					int read = await _input.ReadAsync(contentBuffer.AsMemory(bytesRead, contentLength - bytesRead), _cts.Token);
					if (read == 0) return;
					bytesRead += read;
				}

				string json = Encoding.UTF8.GetString(contentBuffer, 0, contentLength);
				ProcessMessage(json);
			}
		}
		catch (Exception ex)
		{
			PT.PrintErr($"LSP Reader error: {ex.Message}");
		}
		finally
		{
			_isClosed = true;
			foreach (TaskCompletionSource<JsonElement> request in _pendingRequests.Values)
			{
				request.TrySetException(CreateClosedException());
			}
		}
	}

	private static IOException CreateClosedException() => new("The language server is not running");

	private async Task<int> ReadHeaderAsync(byte[] buffer)
	{
		int pos = 0;
		int contentLength = -1;

		while (true)
		{
			int b = _input.ReadByte();
			if (b == -1) return -1;

			buffer[pos++] = (byte)b;

			if (pos >= 4 && buffer[pos - 4] == '\r' && buffer[pos - 3] == '\n' && buffer[pos - 2] == '\r' && buffer[pos - 1] == '\n')
			{
				string headerText = Encoding.ASCII.GetString(buffer, 0, pos - 4);
				foreach (string line in headerText.Split('\n'))
				{
					if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
					{
						contentLength = int.Parse(line[15..].Trim());
					}
				}
				return contentLength;
			}
		}
	}

	private void ProcessMessage(string json)
	{
		try
		{
			using JsonDocument doc = JsonDocument.Parse(json);
			JsonElement root = doc.RootElement;

			// request from the server to the client?
			if (root.TryGetProperty("method", out JsonElement methodReqProp) &&
				root.TryGetProperty("id", out JsonElement serverRequestId))
			{
				HandleServerRequest(methodReqProp.GetString() ?? "", serverRequestId);
				return;
			}

			// response to a request we made?
			if (root.TryGetProperty("id", out JsonElement idProp) && idProp.ValueKind == JsonValueKind.Number)
			{
				int id = idProp.GetInt32();
				if (_pendingRequests.TryGetValue(id, out var tcs))
				{
					if (root.TryGetProperty("result", out JsonElement result))
					{
						tcs.TrySetResult(result.Clone());
					}
					else if (root.TryGetProperty("error", out JsonElement error))
					{
						tcs.TrySetException(new Exception($"LSP Error: {error}"));
					}
				}
			}
			// notification from the server?
			else if (root.TryGetProperty("method", out JsonElement methodNoti) && methodNoti.ValueKind == JsonValueKind.String)
			{
				if (root.TryGetProperty("params", out JsonElement param))
				{
					HandleServerNotification(methodNoti.GetString() ?? "", param);
				}
			}
		}
		catch (Exception ex)
		{
			PT.PrintErr($"Error processing LSP message: {ex.Message}");
		}
	}

	// Virtual hooks that derived lsp clients can override
	protected virtual void HandleServerNotification(string method, JsonElement param) { }
	protected virtual void HandleServerRequest(string method, JsonElement id) { }

	public virtual void Dispose()
	{
		_isClosed = true;
		_cts.Cancel();
		_readerTask?.Wait(TimeSpan.FromSeconds(1));
		_cts.Dispose();
		GC.SuppressFinalize(this);
	}
}
