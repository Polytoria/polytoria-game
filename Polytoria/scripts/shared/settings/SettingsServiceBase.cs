// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.IO;

namespace Polytoria.Shared.Settings;

public abstract class SettingsServiceBase : ISettingsContext, IDisposable
{
	/// <summary>
	/// Settings file location, relative to the user data directory.
	/// </summary>
	protected abstract string SettingsFileName { get; }
	protected abstract IReadOnlyDictionary<string, SettingDef> Registry { get; }

	protected string SettingsPath => ResolvePath(SettingsFileName);

	protected readonly Dictionary<string, object?> _values = [];
	private readonly string _dataDirectory;
	private readonly bool _headless;
	private bool _saveQueued;
	private bool _dirty;

	public event Action<SettingChangedEvent>? Changed;

	protected SettingsServiceBase(string? dataDirectory)
	{
		_dataDirectory = dataDirectory ?? SettingsPaths.UserDataDirectory;
		_headless = Globals.IsHeadless;
		if (!_headless)
			Globals.BeforeQuit += SaveIfDirty;
	}

	public void Dispose()
	{
		if (!_headless)
		{
			Globals.BeforeQuit -= SaveIfDirty;
			SaveIfDirty();
		}
		GC.SuppressFinalize(this);
	}

	public virtual T Get<T>(string key)
	{
		if (_values.TryGetValue(key, out object? value) && value is T typed)
			return typed;

		if (Registry.TryGetValue(key, out var def))
			return (T)def.ConvertToType(def.UntypedDefault);

		throw new KeyNotFoundException($"Setting key '{key}' is not registered.");
	}

	public virtual object? GetUntyped(string key)
	{
		if (_values.TryGetValue(key, out object? value))
			return value;

		if (Registry.TryGetValue(key, out var def))
			return def.UntypedDefault;

		throw new KeyNotFoundException($"Setting key '{key}' is not registered.");
	}

	public virtual void Set<T>(string key, T value)
	{
		if (!Registry.TryGetValue(key, out var def))
			throw new KeyNotFoundException($"Setting key '{key}' is not registered.");

		object normalized = def.ConvertToType(value);

		object? oldValue = GetUntyped(key);
		if (Equals(oldValue, normalized))
			return;

		_values[key] = normalized;
		_dirty = true;
		Changed?.Invoke(new SettingChangedEvent(key, oldValue, normalized, def.RequiresRestart));
		OnAfterSet(key, normalized);
		QueueSave();
	}

	protected virtual void OnAfterSet(string key, object normalizedValue) { }

	protected string ResolvePath(string fileName)
	{
		return Path.Combine(_dataDirectory, fileName);
	}

	protected void LoadFile()
	{
		SettingsFileUtility.Load(SettingsPath, _values, Registry);
	}

	protected void ApplyDefaults()
	{
		foreach (var pair in Registry)
		{
			if (!_values.ContainsKey(pair.Key))
				_values[pair.Key] = pair.Value.UntypedDefault;
		}
	}

	protected void QueueSave()
	{
		if (_saveQueued)
			return;

		_saveQueued = true;
		// Runs immediately when Godot isn't available
		PT.CallDeferred(() =>
		{
			_saveQueued = false;
			SaveIfDirty();
		});
	}

	public void Save()
	{
		if (SettingsFileUtility.Save(SettingsPath, _values))
			_dirty = false;
	}

	private void SaveIfDirty()
	{
		if (_dirty)
			Save();
	}
}
