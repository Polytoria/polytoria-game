// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Datamodel.Resources;
using Polytoria.Enums;
using Polytoria.Utils;

namespace Polytoria.Datamodel;

[Instantiable]
public partial class UILabel : UIView
{
	private readonly Label _label = new();
	private RichTextLabel? _richLabel;
	private readonly TextSizeFitter _textSizeFitter = new();

	private string _text = "";
	private Color _textColor;
	private float _fontSize;
	private int _appliedTextSize = -1;
	private bool _autoSize;
	private float _maxAutoSize;
	private bool _useRichText;
	private TextHorizontalAlignmentEnum _justify;
	private TextVerticalAlignmentEnum _verticalAlign;
	private BuiltInFontAsset.BuiltInTextFontPresetEnum _fontPreset;
	private FontAsset? _fontAsset;
	private float _outlineWidth;
	private Color _outlineColor;
	private TextTrimmingEnum _textTrimming;
	private bool _textWrapped;

	public const float FontScaleConversion = 1.35f;

	[Editable, ScriptProperty]
	public string Text
	{
		get => _text;
		set
		{
			if (_text == value) return;
			_text = value;
			RefreshDisplayText();
			UpdateText();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public Color TextColor
	{
		get => _textColor;
		set
		{
			_textColor = value;
			_label.AddThemeColorOverride("font_color", _textColor);
			_richLabel?.AddThemeColorOverride("default_color", _textColor);
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public float OutlineWidth
	{
		get => _outlineWidth;
		set
		{
			_outlineWidth = value;
			_label.AddThemeConstantOverride("outline_size", (int)value);
			_richLabel?.AddThemeConstantOverride("outline_size", (int)value);
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public Color OutlineColor
	{
		get => _outlineColor;
		set
		{
			_outlineColor = value;
			_label.AddThemeColorOverride("font_outline_color", value);
			_richLabel?.AddThemeColorOverride("font_outline_color", value);
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public TextHorizontalAlignmentEnum HorizontalAlignment
	{
		get => _justify;
		set
		{
			_justify = value;

			switch (value)
			{
				case TextHorizontalAlignmentEnum.Left:
					_label.HorizontalAlignment = Godot.HorizontalAlignment.Left;
					break;
				case TextHorizontalAlignmentEnum.Right:
					_label.HorizontalAlignment = Godot.HorizontalAlignment.Right;
					break;
				case TextHorizontalAlignmentEnum.Center:
					_label.HorizontalAlignment = Godot.HorizontalAlignment.Center;
					break;
			}

			_richLabel?.HorizontalAlignment = _label.HorizontalAlignment;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public TextVerticalAlignmentEnum VerticalAlignment
	{
		get => _verticalAlign;
		set
		{
			_verticalAlign = value;

			switch (value)
			{
				case TextVerticalAlignmentEnum.Top:
					_label.VerticalAlignment = Godot.VerticalAlignment.Top;
					break;
				case TextVerticalAlignmentEnum.Middle:
					_label.VerticalAlignment = Godot.VerticalAlignment.Center;
					break;
				case TextVerticalAlignmentEnum.Bottom:
					_label.VerticalAlignment = Godot.VerticalAlignment.Bottom;
					break;
			}
			;

			_richLabel?.VerticalAlignment = _label.VerticalAlignment;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public float FontSize
	{
		get => _fontSize;
		set
		{
			_fontSize = value;
			UpdateText();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public bool AutoSize
	{
		get => _autoSize;
		set
		{
			bool changed = _autoSize != value;
			if (changed && _autoSize) NodeControl.Resized -= UpdateText;

			_autoSize = value;
			if (changed && _autoSize) NodeControl.Resized += UpdateText;

			UpdateText();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public float MaxAutoSize
	{
		get => _maxAutoSize;
		set
		{
			_maxAutoSize = value;
			UpdateText();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public bool UseRichText
	{
		get => _useRichText;
		set
		{
			_useRichText = value;
			if (_useRichText) _richLabel ??= CreateRichLabel();
			_label.Visible = !_useRichText;
			_richLabel?.Visible = _useRichText;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, Export]
	public FontAsset? FontAsset
	{
		get => _fontAsset;
		set
		{
			ResourceAsset.Assign(ref _fontAsset, value, this, OnFontLoaded);
			if (_fontAsset != null)
			{
				if (_fontAsset.IsResourceLoaded && _fontAsset.Resource != null)
				{
					OnFontLoaded(_fontAsset.Resource);
				}
				else
				{
					_fontAsset.QueueLoadResource();
				}
			}
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, NoSync, Attributes.Obsolete("Use FontAsset instead"), CloneIgnore]
	public BuiltInFontAsset.BuiltInTextFontPresetEnum Font
	{
		get => _fontPreset;
		set
		{
			_fontPreset = value;
			FontAsset = new BuiltInFontAsset()
			{
				FontPreset = _fontPreset
			};
		}
	}

	[Editable, ScriptProperty, DefaultValue(TextTrimmingEnum.None)]
	public TextTrimmingEnum TextTrimming
	{
		get => _textTrimming;
		set
		{
			_textTrimming = value;
			_label.TextOverrunBehavior = value switch
			{
				TextTrimmingEnum.None => TextServer.OverrunBehavior.NoTrimming,
				TextTrimmingEnum.Character => TextServer.OverrunBehavior.TrimChar,
				TextTrimmingEnum.Word => TextServer.OverrunBehavior.TrimWord,
				TextTrimmingEnum.CharacterEllipsis => TextServer.OverrunBehavior.TrimEllipsis,
				TextTrimmingEnum.WordEllipsis => TextServer.OverrunBehavior.TrimWordEllipsis,
				_ => TextServer.OverrunBehavior.NoTrimming,
			};
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue(true)]
	public bool TextWrapped
	{
		get => _textWrapped;
		set
		{
			_textWrapped = value;

			_label.AutowrapMode = _textWrapped ? TextServer.AutowrapMode.WordSmart : TextServer.AutowrapMode.Off;
			_richLabel?.AutowrapMode = _label.AutowrapMode;

			UpdateText();
			OnPropertyChanged();
		}
	}

	private void UpdateText()
	{
		if (_autoSize)
		{
			int fittingSize = _textSizeFitter.Fit(_label.GetThemeFont("font"), _text, NodeControl.Size, _textWrapped);
			if (_maxAutoSize > 0 && fittingSize / FontScaleConversion > _maxAutoSize) SetTextSize(_maxAutoSize);
			else SetTextPixelSize(fittingSize);
		}
		else SetTextSize(_fontSize);
	}

	private void SetTextSize(float size)
	{
		SetTextPixelSize((int)(size * FontScaleConversion));
	}

	private void SetTextPixelSize(int size)
	{
		if (size == _appliedTextSize) return;
		_appliedTextSize = size;
		_label.AddThemeFontSizeOverride("font_size", size);
		if (_richLabel != null) ApplyRichTextSize(_richLabel);
	}

	private void ApplyRichTextSize(RichTextLabel richLabel)
	{
		richLabel.BeginBulkThemeOverride();
		richLabel.AddThemeFontSizeOverride("normal_font_size", _appliedTextSize);
		richLabel.AddThemeFontSizeOverride("bold_font_size", _appliedTextSize);
		richLabel.AddThemeFontSizeOverride("bold_italics_font_size", _appliedTextSize);
		richLabel.AddThemeFontSizeOverride("italics_font_size", _appliedTextSize);
		richLabel.AddThemeFontSizeOverride("mono_font_size", _appliedTextSize);
		richLabel.EndBulkThemeOverride();
	}

	private void OnFontLoaded(Resource resource)
	{
		_label.AddThemeFontOverride("font", (Font)resource);
		if (_richLabel != null) ApplyRichFont(_richLabel, (Font)resource);
		_textSizeFitter.Reset();
		UpdateText();
	}

	private static void ApplyRichFont(RichTextLabel richLabel, Font font)
	{
		richLabel.AddThemeFontOverride("normal_font", font);
		richLabel.AddThemeFontOverride("bold_font", font);
		richLabel.AddThemeFontOverride("bold_italics_font", font);
		richLabel.AddThemeFontOverride("italics_font", font);
		richLabel.AddThemeFontOverride("mono_font", font);
	}

	private RichTextLabel CreateRichLabel()
	{
		RichTextLabel richLabel = new()
		{
			BbcodeEnabled = true,
			ScrollActive = false,
			ShortcutKeysEnabled = false,
			MouseFilter = Control.MouseFilterEnum.Ignore,
			ClipContents = false,
			HorizontalAlignment = _label.HorizontalAlignment,
			VerticalAlignment = _label.VerticalAlignment,
			AutowrapMode = _label.AutowrapMode,
			Text = _label.Text,
		};
		richLabel.AddThemeColorOverride("default_color", _textColor);
		richLabel.AddThemeColorOverride("font_outline_color", _outlineColor);
		richLabel.AddThemeConstantOverride("outline_size", (int)_outlineWidth);
		ApplyRichTextSize(richLabel);
		if (_label.HasThemeFontOverride("font")) ApplyRichFont(richLabel, _label.GetThemeFont("font"));

		GDNode.AddChild(richLabel, false, @internal: Node.InternalMode.Front);
		richLabel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		return richLabel;
	}

	private void RefreshDisplayText()
	{
		string displayText = Services.FilterService.FilterShownText(_text);
		_richLabel?.Text = displayText;
		_label.Text = displayText;
	}

	public override void Init()
	{
		Services.FilterService.Loaded += RefreshDisplayText;
		GDNode.AddChild(_label, false, @internal: Node.InternalMode.Front);
		_label.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);

		_label.ClipContents = false;
		_label.MouseFilter = Control.MouseFilterEnum.Ignore;
		_label.AddThemeConstantOverride("line_spacing", 0);

		Text = "Text";
		TextColor = new(0, 0, 0);
		FontSize = 16;
		AutoSize = false;
		MaxAutoSize = 0;
		HorizontalAlignment = TextHorizontalAlignmentEnum.Center;
		VerticalAlignment = TextVerticalAlignmentEnum.Middle;
		UseRichText = false;
		OutlineWidth = 0;
		OutlineColor = new(0, 0, 0);

		base.Init();
	}

	public override void PreDelete()
	{
		Services.FilterService.Loaded -= RefreshDisplayText;
		if (_autoSize)
		{
			NodeControl.Resized -= UpdateText;
			_autoSize = false;
		}

		base.PreDelete();
	}
}
