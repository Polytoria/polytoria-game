// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Datamodel;
using Polytoria.Datamodel.Services;
using Polytoria.Shared;
using Polytoria.Utils;
using Polytoria.Utils.Compression;
using System;
using System.Collections.Generic;
using System.Linq;
using static Polytoria.Datamodel.Services.NetworkService;

namespace Polytoria.Networking.Synchronizers;

[Internal]
public partial class NetworkScriptSync : Instance
{
	internal NetworkService NetService = null!;

	// Scripts that need their bytecode from the server
	private readonly List<Datamodel.Script> _sourceRequests = [];

	// The last batch sent to a joining player, it stays valid until a script changes
	private List<NetBatchScriptData> _batchScripts = [];
	private byte[]? _batchData;

	private static readonly bool _useNetworkLog = false;

	static NetworkScriptSync()
	{
		if (Globals.IsInGDEditor) return;
		_useNetworkLog = OS.HasFeature("netlog");
	}

	public override void PreDelete()
	{
		_sourceRequests.Clear();
		_batchScripts.Clear();
		_batchData = null;
		base.PreDelete();
	}

	public void SyncScriptsToPeer(int peerID)
	{
		NetworkedObject[] allNetObjs = NetService.Root.GetReplicateDescendants();
		List<NetBatchScriptData> data = [];

		foreach (NetworkedObject item in allNetObjs)
		{
			if (item is ClientScript || item is ModuleScript)
			{
				if (item is Datamodel.Script cs)
				{
					if (_useNetworkLog) { PT.Print($"[Net] [ScriptSync] Packing {cs.Name} source"); }
					try
					{
						cs.TryCompile();
					}
					catch (Exception ex)
					{
						RpcId(peerID, nameof(NetLogCompileError), ex.Message);
						continue;
					}
					data.Add(new() { NetID = cs.NetworkedObjectID, Bytecode = cs.Bytecode! });
				}
			}
		}

		if (_batchData == null || !IsSameBatch(data, _batchScripts))
		{
			_batchData = ZstdCompressionUtils.Compress(SerializeUtils.Serialize<NetBatchScriptData[]>([.. data]));
			_batchScripts = data;
		}
		RpcId(peerID, nameof(NetRecvAllScripts), _batchData, true);
	}

	private static bool IsSameBatch(List<NetBatchScriptData> a, List<NetBatchScriptData> b)
	{
		if (a.Count != b.Count) return false;

		// Recompiling a script gives it a new array, so comparing the references is enough
		for (int i = 0; i < a.Count; i++)
		{
			if (a[i].NetID != b[i].NetID || a[i].Bytecode != b[i].Bytecode) return false;
		}
		return true;
	}

	[NetRpc(AuthorityMode.Server, TransferMode = TransferMode.Reliable)]
	private void NetRecvAllScripts(byte[] rawBytes, bool isFirstInit)
	{
		NetBatchScriptData[] scriptsData;
		try
		{
			scriptsData = SerializeUtils.Deserialize<NetBatchScriptData[]>(ZstdCompressionUtils.Decompress(rawBytes)) ?? [];
		}
		catch (Exception ex)
		{
			PT.PrintErr("[ScriptSync] Failed to deserialize script batch: ", ex);
			return;
		}

		foreach (NetBatchScriptData item in scriptsData)
		{
			NetworkedObject? obj = NetService.Root.GetNetObjectFromID(item.NetID);

			if (obj != null && (obj is ClientScript || obj is ModuleScript))
			{
				if (obj is Datamodel.Script s)
				{
					if (_useNetworkLog) { PT.Print($"[Net] [ScriptSync] Recv {s.Name} source"); }
					s.Bytecode = item.Bytecode;
				}
			}
			else
			{
				GD.PushWarning("[ScriptSync] ", item.NetID, " not found");
			}
		}

		if (isFirstInit)
		{
			NetService.NetScriptSyncd();
		}
	}

	/// <summary>
	/// Ask the server for the bytecode of a script that was replicated after the script batch
	/// </summary>
	public void RequestSource(Datamodel.Script script)
	{
		if (!NetService.IsClientScriptReplicateDone || script.Bytecode != null || script.Source != "") return;

		if (_sourceRequests.Count == 0)
		{
			Callable.From(SendSourceRequests).CallDeferred();
		}
		_sourceRequests.Add(script);
	}

	private void SendSourceRequests()
	{
		// Modules go first, client scripts start once their bytecode arrives and may require them right away
		foreach (Datamodel.Script script in _sourceRequests.OrderBy(s => s is ClientScript))
		{
			// Local clones have no ID, the server doesn't know them
			if (script.IsDeleted || script.Bytecode != null || script.NetworkedObjectID == "") continue;
			RpcId(1, nameof(NetReqSource), script.NetworkedObjectID);
		}
		_sourceRequests.Clear();
	}

	[NetRpc(AuthorityMode.Any, TransferMode = TransferMode.Reliable)]
	private void NetReqSource(string netID)
	{
		int r = RemoteSenderId;
		if (NetService.Root.Players.GetPlayerFromPeerID(r) == null) return;

		NetworkedObject? obj = NetService.Root.GetNetObjectFromID(netID);
		if (obj is Datamodel.Script script && script.ShouldReplicate && script is ClientScript or ModuleScript)
		{
			try
			{
				script.TryCompile();
			}
			catch (Exception ex)
			{
				RpcId(r, nameof(NetLogCompileError), ex.Message);
				return;
			}
			RpcId(r, nameof(NetRecvSource), netID, script.Bytecode);
		}
	}

	[NetRpc(AuthorityMode.Server, TransferMode = TransferMode.Reliable)]
	private void NetRecvSource(string netID, byte[] byteCode)
	{
		// There is no bytecode for a script without source
		if (byteCode is not { Length: > 0 }) return;

		NetworkedObject? obj = NetService.Root.GetNetObjectFromID(netID);
		if (obj is Datamodel.Script script && script is ClientScript or ModuleScript)
		{
			script.Bytecode = byteCode;
			if (script is ClientScript { IsWaitingForDispatch: false })
			{
				script.TryRun();
			}
		}
	}

	[NetRpc(AuthorityMode.Server, TransferMode = TransferMode.Reliable)]
	private void NetLogCompileError(string msg)
	{
		NetService.Root.ScriptService.Logger.DispatchLog(new() { Content = msg, LogType = Scripting.LogDispatcher.LogTypeEnum.Error });
	}
}
