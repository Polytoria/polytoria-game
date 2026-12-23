// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Scripting;
using System;
using System.Text;
using static Polytoria.Scripting.LogDispatcher;

namespace Polytoria.Client.UI;

public partial class DebugConsoleTab : Control
{
	public const string ErrorColorHex = "#F95D5D";
	public const string WarningColorHex = "#FFBC58";
	public const string ServerColorHex = "#0097FF";
	public const string ClientColorHex = "#F95D5D";

	private readonly ConsoleLogHistory _history = new();

	[Export] public RichTextLabel TextLabel = null!;
	public LogDispatcher Logger = null!;

	public override void _Ready()
	{
		Logger = CoreUIRoot.Singleton.Root.ScriptService.Logger;
		TextLabel.Text = "";
		Logger.NewLog += OnNewLog;
		Logger.LogSynchronized += OnLogSynchronized;
	}

	public override void _Process(double delta)
	{
		if (_history.HasPending && IsVisibleInTree())
		{
			ShowPendingLogs();
		}

		base._Process(delta);
	}

	private void OnLogSynchronized(LogData[] logs)
	{
		foreach (LogData item in logs)
		{
			OnNewLog(item);
		}
	}

	private void OnNewLog(LogData data)
	{
		_history.Add(data);
	}

	private void ShowPendingLogs()
	{
		ReadOnlySpan<LogData> logs = _history.TakePending(out bool replacesText);
		StringBuilder text = new();

		foreach (LogData item in logs)
			BuildLogLine(text, item);

		if (replacesText)
			TextLabel.Text = text.ToString();
		else
			TextLabel.AppendText(text.ToString());
	}

	private static void BuildLogLine(StringBuilder sb, LogData item)
	{
		string dotColor = (item.LogFrom == LogFromEnum.Client) ? ClientColorHex : ServerColorHex;

		sb.Append("[color=")
			.Append(dotColor)
			.Append("]•[/color] ");

		if (item.LogType == LogTypeEnum.Error)
			sb.Append("[color=").Append(ErrorColorHex).Append(']');
		else if (item.LogType == LogTypeEnum.Warning)
			sb.Append("[color=").Append(WarningColorHex).Append(']');

		sb.Append('[')
			.Append(item.LoggedAt.ToLongTimeString())
			.Append("] ")
			.Append(item.Content);

		if (item.LogType == LogTypeEnum.Error || item.LogType == LogTypeEnum.Warning)
			sb.Append("[/color]");

		sb.Append('\n');
	}
}
