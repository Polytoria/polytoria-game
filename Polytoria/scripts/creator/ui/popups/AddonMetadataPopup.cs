// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using static Polytoria.Creator.Managers.AddonsManager;

namespace Polytoria.Creator.UI.Popups;

public sealed partial class AddonMetadataPopup : PopupWindowBase
{
	[Export] private LineEdit _nameEdit = null!;
	[Export] private LineEdit _authorEdit = null!;
	[Export] private LineEdit _versionEdit = null!;
	[Export] private TextEdit _descriptionEdit = null!;
	[Export] private Button _installBtn = null!;
	[Export] private Button _cancelBtn = null!;

	public AddonMetadata Defaults;
	public AddonMetadata? Result { get; private set; }

	public override void _Ready()
	{
		base._Ready();
		_nameEdit.Text = Defaults.Name;
		_authorEdit.Text = Defaults.Author ?? "";
		_versionEdit.Text = Defaults.Version;
		_descriptionEdit.Text = Defaults.Description ?? "";
		_nameEdit.GrabFocus();

		_nameEdit.TextChanged += text => _installBtn.Disabled = string.IsNullOrWhiteSpace(text);
		_installBtn.Pressed += Submit;
		_cancelBtn.Pressed += QueueFree;
	}

	private void Submit()
	{
		Result = new()
		{
			Name = _nameEdit.Text.Trim(),
			Author = _authorEdit.Text.Trim(),
			Version = _versionEdit.Text,
			Description = _descriptionEdit.Text.Trim(),
		};
		QueueFree();
	}
}
