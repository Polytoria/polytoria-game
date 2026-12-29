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
	private readonly RichTextLabel _richLabel = new();

	private int _appliedTextSize = -1;

	public const float FontScaleConversion = 1.35f;

	[Editable, ScriptProperty]
	public string Text
	{
		get;
		set
		{
			if (field == value) return;
			field = value;
			RefreshDisplayText();
			UpdateText();
			OnPropertyChanged();
		}
	} = "";

	[Editable, ScriptProperty]
	public Color TextColor
	{
		get;
		set
		{
			field = value;
			_label.AddThemeColorOverride("font_color", field);
			_richLabel.AddThemeColorOverride("default_color", field);
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public float OutlineWidth
	{
		get;
		set
		{
			field = value;
			_label.AddThemeConstantOverride("outline_size", (int)value);
			_richLabel.AddThemeConstantOverride("outline_size", (int)value);
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public Color OutlineColor
	{
		get;
		set
		{
			field = value;
			_label.AddThemeColorOverride("font_outline_color", value);
			_richLabel.AddThemeColorOverride("font_outline_color", value);
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public TextHorizontalAlignmentEnum HorizontalAlignment
	{
		get;
		set
		{
			field = value;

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

			_richLabel.HorizontalAlignment = _label.HorizontalAlignment;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public TextVerticalAlignmentEnum VerticalAlignment
	{
		get;
		set
		{
			field = value;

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

			_richLabel.VerticalAlignment = _label.VerticalAlignment;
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
			UpdateText();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public bool AutoSize
	{
		get;
		set
		{
			if (field != value) return;
			if (field) NodeControl.Resized -= UpdateText;

			field = value;
			if (field) NodeControl.Resized += UpdateText;

			UpdateText();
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
			UpdateText();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public bool UseRichText
	{
		get;
		set
		{
			field = value;
			_label.Visible = !field;
			_richLabel.Visible = field;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, Export]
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

	[Editable, ScriptProperty, DefaultValue(TextTrimmingEnum.None)]
	public TextTrimmingEnum TextTrimming
	{
		get;
		set
		{
			field = value;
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
		get;
		set
		{
			field = value;

			_label.AutowrapMode = _richLabel.AutowrapMode =
				field ? TextServer.AutowrapMode.WordSmart : TextServer.AutowrapMode.Off;

			UpdateText();
			OnPropertyChanged();
		}
	}

	private void UpdateText()
	{
		if (AutoSize)
		{
			float autoSize = TextUtils.BoundsToTextSize(_label.GetThemeFont("font"), Text, NodeControl.Size, TextWrapped) / FontScaleConversion;
			if (MaxAutoSize > 0 && autoSize > MaxAutoSize) SetTextSize(MaxAutoSize);
			else SetTextSize(autoSize);
		}
		else SetTextSize(FontSize);
	}

	private void SetTextSize(float size)
	{
		int setto = (int)(size * FontScaleConversion);
		if (setto == _appliedTextSize) return;
		_appliedTextSize = setto;
		_label.AddThemeFontSizeOverride("font_size", setto);
		_richLabel.AddThemeFontSizeOverride("normal_font_size", setto);
		_richLabel.AddThemeFontSizeOverride("bold_font_size", setto);
		_richLabel.AddThemeFontSizeOverride("bold_italics_font_size", setto);
		_richLabel.AddThemeFontSizeOverride("italics_font_size", setto);
		_richLabel.AddThemeFontSizeOverride("mono_font_size", setto);
	}

	private void OnFontLoaded(Resource resource)
	{
		_label.AddThemeFontOverride("font", (Font)resource);
		_richLabel.AddThemeFontOverride("normal_font", (Font)resource);
		_richLabel.AddThemeFontOverride("bold_font", (Font)resource);
		_richLabel.AddThemeFontOverride("bold_italics_font", (Font)resource);
		_richLabel.AddThemeFontOverride("italics_font", (Font)resource);
		_richLabel.AddThemeFontOverride("mono_font", (Font)resource);
		UpdateText();
	}

	private void RefreshDisplayText()
	{
#if GODOT_IOS
			string displayText = Services.FilterService.Filter(Text);
			_richLabel.Text = displayText;
			_label.Text = displayText;
#else
		_richLabel.Text = Text;
		_label.Text = Text;
#endif
	}

	public override void Init()
	{
		Services.FilterService.Loaded += RefreshDisplayText; ;
		GDNode.AddChild(_label, @internal: Node.InternalMode.Front);
		GDNode.AddChild(_richLabel, @internal: Node.InternalMode.Front);
		_richLabel.Text = "";
		_richLabel.BbcodeEnabled = true;
		_richLabel.ScrollActive = false;
		_richLabel.ShortcutKeysEnabled = false;
		_richLabel.MouseFilter = Control.MouseFilterEnum.Ignore;
		_richLabel.ClipContents = false;
		_richLabel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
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
		AutoSize = false;

		base.PreDelete();
	}
}
