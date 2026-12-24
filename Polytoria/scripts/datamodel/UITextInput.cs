// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Datamodel.Resources;
using Polytoria.Enums;
using Polytoria.Scripting;
using Polytoria.Utils;
using System;

namespace Polytoria.Datamodel;

[Instantiable]
public partial class UITextInput : UIView
{
	private readonly TextEdit _textEdit = new();
	private readonly LineEdit _lineEdit = new();

	[Editable, ScriptProperty]
	public string Text
	{
		get
		{
			if (_lineEdit.Visible) return Services.FilterService.Filter(_lineEdit.Text);
			if (_textEdit.Visible) return Services.FilterService.Filter(_textEdit.Text);
			return "";
		}
		set
		{
			_lineEdit.Text = value;
			_textEdit.Text = value;
			UpdateTextSize();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public Color TextColor
	{
		get;
		set
		{
			field = value;
			_textEdit.AddThemeColorOverride("font_color", field);
			_lineEdit.AddThemeColorOverride("font_color", field);
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public TextHorizontalAlignmentEnum JustifyText
	{
		get;
		set
		{
			field = value;

			switch (value)
			{
				case TextHorizontalAlignmentEnum.Left:
					_lineEdit.Alignment = Godot.HorizontalAlignment.Left;
					break;
				case TextHorizontalAlignmentEnum.Right:
					_lineEdit.Alignment = Godot.HorizontalAlignment.Right;
					break;
				case TextHorizontalAlignmentEnum.Center:
					_lineEdit.Alignment = Godot.HorizontalAlignment.Center;
					break;
			}

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public float FontSize
	{
		get;
		set
		{
			field = value;
			UpdateTextSize();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public bool AutoSize
	{
		get;
		set
		{
			if (field == value) return;
			if (field) NodeControl.Resized -= UpdateTextSize;

			field = value;
			if (field) NodeControl.Resized += UpdateTextSize;

			UpdateTextSize();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public float MaxAutoSize
	{
		get;
		set
		{
			field = value;
			UpdateTextSize();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public bool MultiLine
	{
		get;
		set
		{
			field = value;
			_textEdit.Visible = field;
			_lineEdit.Visible = !field;
			UpdateTextSize();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public string Placeholder
	{
		get;
		set
		{
			field = value;
			_textEdit.PlaceholderText = field;
			_lineEdit.PlaceholderText = field;
			UpdateTextSize();
			OnPropertyChanged();
		}
	} = "";

	[Editable, ScriptProperty]
	public Color PlaceholderColor
	{
		get;
		set
		{
			field = value;
			_textEdit.AddThemeColorOverride("font_placeholder_color", field);
			_lineEdit.AddThemeColorOverride("font_placeholder_color", field);
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public Color ReadOnlyColor
	{
		get;
		set
		{
			field = value;
			_textEdit.AddThemeColorOverride("font_readonly_color", field);
			_lineEdit.AddThemeColorOverride("font_uneditable_color", field);
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public bool ReadOnly
	{
		get;
		set
		{
			field = value;
			_textEdit.Editable = !field;
			_lineEdit.Editable = !field;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public FontAsset? FontAsset
	{
		get;
		set
		{
			if (field != null && field != value)
			{
				field.ResourceLoaded -= OnFontLoaded;
				field.UnlinkFrom(this);
			}

			field = value;
			if (field != null)
			{
				field.LinkTo(this);
				field.ResourceLoaded += OnFontLoaded;

				if (field.IsResourceLoaded && field.Resource != null)
				{
					OnFontLoaded(field.Resource);
				}
				else
				{
					field.QueueLoadResource();
				}
			}

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, NoSync, Attributes.Obsolete("Use FontAsset instead"), CloneIgnore]
	public BuiltInFontAsset.BuiltInTextFontPresetEnum Font
	{
		get;
		set
		{
			field = value;
			FontAsset = new BuiltInFontAsset()
			{
				FontPreset = field
			};
		}
	}

	[ScriptProperty] public PTSignal<string> Submitted { get; } = new();
	[ScriptProperty] public PTSignal<string> Changed { get; } = new();
	[ScriptProperty] public PTSignal FocusEnter { get; } = new();
	[ScriptProperty] public PTSignal FocusExit { get; } = new();

	private void OnFontLoaded(Resource resource)
	{
		_textEdit.AddThemeFontOverride("font", (Font)resource);
		_lineEdit.AddThemeFontOverride("font", (Font)resource);
		UpdateTextSize();
	}

	private void UpdateTextSize()
	{
		if (AutoSize)
		{
			string textDisplayed = !string.IsNullOrEmpty(Text) ? Text : Placeholder;
			float autoSize = TextUtils.BoundsToTextSize(_textEdit.GetThemeFont("font"), textDisplayed, NodeControl.Size, MultiLine) / UILabel.FontScaleConversion;
			if (MaxAutoSize > 0 && autoSize > MaxAutoSize) SetTextSize(MaxAutoSize);
			else SetTextSize(autoSize);
		}
		else SetTextSize(FontSize);
	}

	private void SetTextSize(float size)
	{
		int setto = Convert.ToInt32(size * UILabel.FontScaleConversion);
		_textEdit.AddThemeFontSizeOverride("font_size", setto);
		_lineEdit.AddThemeFontSizeOverride("font_size", setto);
	}

	public override void Init()
	{
		GDNode.AddChild(_textEdit, false, Node.InternalMode.Front);
		GDNode.AddChild(_lineEdit, false, Node.InternalMode.Front);
		_textEdit.SetAnchorsPreset(Control.LayoutPreset.FullRect);
		_lineEdit.SetAnchorsPreset(Control.LayoutPreset.FullRect);

		_textEdit.ContextMenuEnabled = false;
		_lineEdit.ContextMenuEnabled = false;

		StyleBoxEmpty empty = new();

		_textEdit.AddThemeStyleboxOverride("normal", empty);
		_textEdit.AddThemeStyleboxOverride("read_only", empty);
		_textEdit.AddThemeStyleboxOverride("focus", empty);
		_lineEdit.AddThemeStyleboxOverride("normal", empty);
		_lineEdit.AddThemeStyleboxOverride("read_only", empty);
		_lineEdit.AddThemeStyleboxOverride("focus", empty);
		_textEdit.MouseDefaultCursorShape = _lineEdit.MouseDefaultCursorShape = Control.CursorShape.Ibeam;
		_textEdit.AddThemeConstantOverride("line_spacing", 0);

		// Set pass
		_textEdit.MouseFilter = Control.MouseFilterEnum.Pass;
		_lineEdit.MouseFilter = Control.MouseFilterEnum.Pass;

		// Register focus enter/exit
		_textEdit.FocusEntered += OnTextEditFocusEntered;
		_textEdit.FocusExited += OnTextEditFocusExited;
		_lineEdit.FocusEntered += OnLineEditFocusEntered;
		_lineEdit.FocusExited += OnLineEditFocusExited;

		// Register text changed
		_textEdit.TextChanged += OnTextEditTextChanged;
		_lineEdit.TextChanged += OnLineEditTextChanged;
		_lineEdit.TextSubmitted += OnLineEditTextSubmitted;

		Text = "";
		Placeholder = "Type here...";
		TextColor = new(0, 0, 0);
		PlaceholderColor = new(0, 0, 0, 0.5f);
		ReadOnlyColor = new(0, 0, 0, 0.2f);
		MultiLine = false;
		FontSize = 16;
		AutoSize = false;
		ReadOnly = false;

		base.Init();
	}

	public override void PreDelete()
	{
		AutoSize = false;

		_textEdit.FocusEntered -= OnTextEditFocusEntered;
		_textEdit.FocusExited -= OnTextEditFocusExited;
		_lineEdit.FocusEntered -= OnLineEditFocusEntered;
		_lineEdit.FocusExited -= OnLineEditFocusExited;

		_textEdit.TextChanged -= OnTextEditTextChanged;
		_lineEdit.TextChanged -= OnLineEditTextChanged;
		_lineEdit.TextSubmitted -= OnLineEditTextSubmitted;

		base.PreDelete();
	}

	[ScriptMethod]
	public void Focus()
	{
		if (_textEdit.Visible) { _textEdit.GrabFocus(); }
		if (_lineEdit.Visible) { _lineEdit.GrabFocus(); }
	}

	[ScriptMethod]
	public void Unfocus()
	{
		_textEdit.ReleaseFocus();
		_lineEdit.ReleaseFocus();
	}


	private void OnTextEditFocusEntered()
	{
		FocusEnter.Invoke();
	}

	private void OnTextEditFocusExited()
	{
		FocusExit.Invoke();
	}

	private void OnLineEditFocusEntered()
	{
		FocusEnter.Invoke();
	}

	private void OnLineEditFocusExited()
	{
		FocusExit.Invoke();
	}

	private void OnTextEditTextChanged()
	{
		Changed.Invoke(Services.FilterService.Filter(_textEdit.Text));
		UpdateTextSize();
	}

	private void OnLineEditTextChanged(string txt)
	{
		Changed.Invoke(Services.FilterService.Filter(txt));
		UpdateTextSize();
	}

	private void OnLineEditTextSubmitted(string str)
	{
		Submitted.Invoke(Services.FilterService.Filter(str));
	}
}
