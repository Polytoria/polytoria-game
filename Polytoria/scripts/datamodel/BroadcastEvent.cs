// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Datamodel.Data;
using Polytoria.Networking;
using Polytoria.Scripting;
using System;

namespace Polytoria.Datamodel;

[Instantiable]
public sealed partial class BroadcastEvent : Instance
{
	private bool _networkReliable;

	/// <summary>
	/// Fires when the a message is received from the server.
	/// </summary>
	[ScriptProperty] public PTSignal<NetMessage> Invoked { get; private set; } = new();

	/// <summary>
	/// Determine whether this network event should send messages to the clients reliably. It's recommended to enable this option when sending a large number of messages.
	/// </summary>
	[Editable, ScriptProperty, DefaultValue(true)]
	public bool NetworkReliable
	{
		get => _networkReliable;
		set
		{
			_networkReliable = value;
			OnPropertyChanged();
		}
	}

	/// <summary>
	/// Broadcasts an event to the server and clients.
	/// </summary>
	/// <param name="msg"></param>
	[ScriptMethod]
	public void Invoke(NetMessage? msg = null, object? _ = null)
	{
		if (!Root.Network.IsServer) throw new System.InvalidOperationException("Invoke can only be called on the server");
		msg ??= new();

		if (NetworkReliable)
		{
			Rpc(nameof(NetClientRecvMsg), msg.Serialize());
		}
		else
		{
			Rpc(nameof(NetClientRecvMsgUnreliable), msg.Serialize());
		}
		Invoked.Invoke(msg);
	}

	[NetRpc(AuthorityMode.Authority, TransferMode = TransferMode.Reliable)]
	private void NetClientRecvMsg(byte[] rawdata)
	{
		RecvMsg(rawdata);
	}

	[NetRpc(AuthorityMode.Authority, TransferMode = TransferMode.UnreliableOrdered)]
	private void NetClientRecvMsgUnreliable(byte[] rawdata)
	{
		RecvMsg(rawdata);
	}


	private async void RecvMsg(byte[] rawdata)
	{
		try
		{
			NetMessage msg = await NetMessage.Deserialize(rawdata);

			Invoked.Invoke(msg);
		}
		catch (Exception e)
		{
			GD.PushError(e);
		}
	}
}
