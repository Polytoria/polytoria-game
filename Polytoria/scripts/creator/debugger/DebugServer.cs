// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Datamodel.Creator;
using Polytoria.Schemas.Debugger;
using Polytoria.Shared;
using Polytoria.Utils;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace Polytoria.Creator.Debugger;

public class DebugServer
{
	private static readonly TimeSpan WorldServerAllocTimeout = TimeSpan.FromSeconds(30);
	public int Port { get; private set; } = 24111;
	public bool ServerStarted { get; private set; } = false;
	private TcpListener _server = null!;

	private readonly List<TcpClient> _tcpClients = [];
	private readonly Dictionary<TcpClient, ClientData> _clientToData = [];

	// Servers that are still starting by process ID
	private readonly Dictionary<int, TaskCompletionSource> _pendingServers = [];

	public void Start()
	{
		if (ServerStarted) return;
		IPAddress localAddr = IPAddress.Parse("127.0.0.1");
		_server = new TcpListener(localAddr, Port);
		_server.Start();
		_ = Task.Run(ServerMainLoop);
		ServerStarted = true;

		PT.Print($"-- Debug server started at {localAddr}:{Port} --");
	}

	private async Task ServerMainLoop()
	{
		while (ServerStarted)
		{
			TcpClient client = await _server.AcceptTcpClientAsync();
			PT.Print("Debug client connected");
			_ = HandleClient(client);
		}
	}

	private async Task HandleClient(TcpClient client)
	{
		// Clients and messages are only handled on the main thread
		PT.CallOnMainThread(() => _tcpClients.Add(client));
		try
		{
			NetworkStream stream = client.GetStream();
			byte[] header = new byte[4];

			while (ServerStarted)
			{
				await stream.ReadExactlyAsync(header);
				byte[] buffer = new byte[BitConverter.ToInt32(header)];
				await stream.ReadExactlyAsync(buffer);
				if (Globals.IsExiting) break;

				IDebugMessage? msg = SerializeUtils.Deserialize<IDebugMessage>(buffer);
				if (msg != null)
				{
					PT.CallOnMainThread(() =>
					{
						try
						{
							OnMessageRecv(client, msg);
						}
						catch (Exception ex)
						{
							PT.PrintErr(ex);
						}
					});
				}
			}
		}
		finally
		{
			client.Close();

			// The engine cannot be called from here while it shuts down
			if (!Globals.IsExiting)
			{
				PT.Print("Debug client disconnected");
				PT.CallOnMainThread(() =>
				{
					_clientToData.Remove(client);
					_tcpClients.Remove(client);
				});
			}
		}
	}

	private void OnMessageRecv(TcpClient from, IDebugMessage msg)
	{
		if (msg is MessageClientData data)
		{
			_clientToData.Add(from, new()
			{
				DebugID = data.DebugID,
				ProcessID = data.ProcessID,
			});

			// Servers are in the list since their start, mobile clients report no process
			List<int> processes = CreatorService.Singleton.LocalTestProcesses;
			if (data.ProcessID != 0 && !processes.Contains(data.ProcessID))
			{
				processes.Add(data.ProcessID);
			}
		}
		else if (msg is MessageLogDispatch log)
		{
			PT.DispatchLog(new() { Content = log.Content, LogFrom = log.LogFrom, LogType = log.LogType });
		}
		else if (msg is MessageNewServerRequest req)
		{
			if (_clientToData.TryGetValue(from, out ClientData cdata))
			{
				StartWorldServer(from, cdata.DebugID, req.WorldPath);
			}
			else
			{
				PT.PrintErr("World join failure: no client data");
			}
		}
		else if (msg is MessageServerReady serverReady)
		{
			if (_clientToData.TryGetValue(from, out ClientData cdata) && _pendingServers.TryGetValue(cdata.ProcessID, out TaskCompletionSource? ready))
			{
				PT.Print("Server start resolved");
				ready.TrySetResult();
			}
		}
	}

	private async void StartWorldServer(TcpClient requester, string debugID, string requestedPath)
	{
		try
		{
			CreatorSession session = CreatorService.LocalTestIDToSession[debugID];
			PT.Print("Server start request: ", requestedPath);

			// Fix .poly extension
			string worldPath = requestedPath;
			if (!worldPath.EndsWith(".poly")) worldPath += ".poly";

			int port = GD.RandRange(20000, 30000);
			int processID = await CreatorService.Singleton.StartLocalTestOnEntry(session.ProjectFolderPath, worldPath, debugID, port, true);

			TaskCompletionSource ready = new();
			_pendingServers[processID] = ready;
			try
			{
				PT.Print($"Awaiting server start.. ({worldPath})");
				await ready.Task.WaitAsync(WorldServerAllocTimeout);
			}
			finally
			{
				_pendingServers.Remove(processID);
			}
			PT.Print("New server started!");

			SendMessage(requester, new MessageNewServerResponse() { WorldPath = requestedPath, Address = "127.0.0.1", Port = port, DebugID = debugID });
		}
		catch (Exception ex)
		{
			PT.PrintErr(ex);

			// Nobody waits for the world once the test was stopped
			if (CreatorService.LocalTestIDToSession.ContainsKey(debugID)) OS.Alert(ex.Message);
		}
	}

	public void BroadcastMessage(IDebugMessage msg)
	{
		foreach (TcpClient client in _tcpClients.ToArray())
		{
			SendMessage(client, msg);
		}
	}

	private static async void SendMessage(TcpClient client, IDebugMessage msg)
	{
		try
		{
			byte[] payload = SerializeUtils.Serialize(msg);
			byte[] data = [.. BitConverter.GetBytes(payload.Length), .. payload];
			await client.GetStream().WriteAsync(data);
		}
		catch (Exception ex)
		{
			// The client can disconnect at any time
			PT.PrintErrV("Debug message not sent: ", ex.Message);
		}
	}

	public void SendTerminateProgram()
	{
		BroadcastMessage(new MessageShutdown());
	}

	private struct ClientData
	{
		public string DebugID;
		public int ProcessID;
	}
}
