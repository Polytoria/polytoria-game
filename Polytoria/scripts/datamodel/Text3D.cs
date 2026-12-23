// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Datamodel.Resources;
using Polytoria.Enums;
using Polytoria.Shared;
using System.Linq;

namespace Polytoria.Datamodel;

[Instantiable]
public sealed partial class Text3D : Dynamic
{
	private const float FontSizeConversion = 10.5f;
	private static readonly string[] _animatedTags = ["[pulse", "[wave", "[tornado", "[shake", "[rainbow"];

	private string _text = "";
	private Label3D _label3D = null!;
	private RichTextLabel _richLabel = null!;
	private Sprite3D _sprite3D = null!;
	private SubViewport? _subViewport;
	private BuiltInFontAsset.BuiltInTextFontPresetEnum _fontPreset = BuiltInFontAsset.BuiltInTextFontPresetEnum.Montserrat;
	private FontAsset? _fontAsset;
	private int _outlineWidth;
	private Color _outlineColor;

	private bool _prevRichTxtEnabled = false;

	private float _fontSize = 16;
	private bool _useRichText = false;
	private bool _isRichTextAnimated = false;
	private bool _shaded = false;
	private bool _visible = false;
	private bool _fixedSize = false;
	private bool _alwaysOnTop = false;

	private TextHorizontalAlignmentEnum _horizontalAlignment = TextHorizontalAlignmentEnum.Center;
	private TextVerticalAlignmentEnum _verticalAlignment = TextVerticalAlignmentEnum.Middle;

	[Editable, ScriptProperty]
	public string Text
	{
		get => _text;
		set
		{
			_text = value;
			RefreshDisplayText();
			RecomputeSize();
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
			_label3D.FontSize = (int)(value * FontSizeConversion);
			if (_useRichText) ApplyRichFontSize();
			RecomputeSize();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public Color Color
	{
		get => _label3D.Modulate;
		set
		{
			_label3D.Modulate = value;
			if (_useRichText) ApplyRichColor();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public int OutlineWidth
	{
		get => _outlineWidth;
		set
		{
			_outlineWidth = value;
			_label3D.OutlineSize = (int)(_outlineWidth * FontSizeConversion);
			if (_useRichText) ApplyRichOutline();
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
			_label3D.OutlineModulate = value;
			if (_useRichText) ApplyRichOutline();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public bool FaceCamera
	{
		get => _label3D.Billboard == BaseMaterial3D.BillboardModeEnum.Enabled;
		set
		{
			_label3D.Billboard = value ? BaseMaterial3D.BillboardModeEnum.Enabled : BaseMaterial3D.BillboardModeEnum.Disabled;
			_sprite3D.Billboard = _label3D.Billboard;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public TextHorizontalAlignmentEnum HorizontalAlignment
	{
		get => _horizontalAlignment;
		set
		{
			_horizontalAlignment = value;

			switch (_horizontalAlignment)
			{
				case TextHorizontalAlignmentEnum.Left:
					_label3D.HorizontalAlignment = Godot.HorizontalAlignment.Left;
					break;
				case TextHorizontalAlignmentEnum.Center:
					_label3D.HorizontalAlignment = Godot.HorizontalAlignment.Center;
					break;
				case TextHorizontalAlignmentEnum.Right:
					_label3D.HorizontalAlignment = Godot.HorizontalAlignment.Right;
					break;
			}
			;

			RecomputeSize();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public TextVerticalAlignmentEnum VerticalAlignment
	{
		get => _verticalAlignment;
		set
		{
			_verticalAlignment = value;

			switch (_verticalAlignment)
			{
				case TextVerticalAlignmentEnum.Top:
					_label3D.VerticalAlignment = Godot.VerticalAlignment.Top;
					break;
				case TextVerticalAlignmentEnum.Middle:
					_label3D.VerticalAlignment = Godot.VerticalAlignment.Center;
					break;
				case TextVerticalAlignmentEnum.Bottom:
					_label3D.VerticalAlignment = Godot.VerticalAlignment.Bottom;
					break;
			}
			;

			RecomputeSize();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public FontAsset? FontAsset
	{
		get => _fontAsset;
		set
		{
			ResourceAsset.Assign(ref _fontAsset, value, this, OnFontLoaded);
			SetFontTo(null);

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

	[Editable, ScriptProperty, NoSync, Attributes.Obsolete("Use FontAsset instead"), CloneIgnore, SaveIgnore]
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

	/// <summary>
	/// NOTE: This is experimental
	/// </summary>
	[Editable, ScriptProperty]
	public bool UseRichText
	{
		get => _useRichText;
		set
		{
			_useRichText = value;

			ApplyVisibleState();
			RecomputeSize();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue(false)]
	public bool Shaded
	{
		get => _shaded;
		set
		{
			_shaded = value;

			_label3D.Shaded = value;
			_sprite3D.Shaded = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue(false)]
	public bool AlwaysOnTop
	{
		get => _alwaysOnTop;
		set
		{
			_alwaysOnTop = value;

			_label3D.NoDepthTest = value;
			_sprite3D.NoDepthTest = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public bool FixedSize
	{
		get => _fixedSize;
		set
		{
			_fixedSize = value;

			_label3D.FixedSize = value;
			_sprite3D.FixedSize = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public bool Visible
	{
		get => _visible;
		set
		{
			_visible = value;

			ApplyVisibleState();
			OnPropertyChanged();
		}
	}

	private void OnFontLoaded(Resource resource)
	{
		SetFontTo((Font)resource);
	}

	private void SetFontTo(Font? f)
	{
		_label3D.Font = f;
		if (_useRichText) ApplyRichFont();
		RecomputeSize();
	}

	private void ApplyRichFontSize()
	{
		int size = _label3D.FontSize;
		_richLabel.AddThemeFontSizeOverride("normal_font_size", size);
		_richLabel.AddThemeFontSizeOverride("bold_font_size", size);
		_richLabel.AddThemeFontSizeOverride("bold_italics_font_size", size);
		_richLabel.AddThemeFontSizeOverride("italics_font_size", size);
		_richLabel.AddThemeFontSizeOverride("mono_font_size", size);
	}

	private void ApplyRichColor()
	{
		_richLabel.Modulate = _label3D.Modulate;
		RedrawRichText();
	}

	private void ApplyRichOutline()
	{
		_richLabel.AddThemeConstantOverride("outline_size", _label3D.OutlineSize);
		_richLabel.AddThemeColorOverride("font_outline_color", _outlineColor);
	}

	private void ApplyRichFont()
	{
		if (_label3D.Font is not Font font) return;
		_richLabel.AddThemeFontOverride("normal_font", font);
		_richLabel.AddThemeFontOverride("mono_font", font);
	}

	private void RedrawRichText()
	{
		// Static text only has to be rendered once, the viewport keeps the image.
		// Animated text is rendered every frame, so skip it while it's off screen.
		_subViewport?.RenderTargetUpdateMode = _isRichTextAnimated ? SubViewport.UpdateMode.WhenVisible : SubViewport.UpdateMode.Once;
	}

	private void ApplyRichText()
	{
		string text = _label3D.Text;
		_isRichTextAnimated = _animatedTags.Any(text.Contains);
		_richLabel.Text = text;
	}

	private void ApplyVisibleState()
	{
		SetEnableRichTextViewport(_useRichText);

		if (_useRichText)
		{
			_sprite3D.Texture = _subViewport?.GetTexture();
			_sprite3D.Visible = _visible;
			_label3D.Visible = false;
		}
		else
		{
			_label3D.Visible = _visible;
			_sprite3D.Visible = false;
		}
	}

	private void RecomputeSize()
	{
		if (!UseRichText) return;
		PT.CallDeferred(() =>
		{
			if (!Node.IsInstanceValid(_richLabel)) return;
			if (!Node.IsInstanceValid(_subViewport)) return;
			if (!UseRichText) return;
			Vector2 offset = Vector2.Zero;
			Vector2I size = new Vector2I(_richLabel.GetContentWidth(), _richLabel.GetContentHeight()).Clamp(Vector2I.Zero, new(16384, 16384));
			_subViewport.Size = size;
			RedrawRichText();
			switch (_horizontalAlignment)
			{
				case TextHorizontalAlignmentEnum.Left:
					offset.X = size.X / 2;
					break;
				case TextHorizontalAlignmentEnum.Center:
					offset.X = 0;
					break;
				case TextHorizontalAlignmentEnum.Right:
					offset.X = -(size.X / 2);
					break;
			}
			;

			switch (_verticalAlignment)
			{
				case TextVerticalAlignmentEnum.Top:
					offset.Y = size.Y / 2;
					break;
				case TextVerticalAlignmentEnum.Middle:
					offset.Y = 0;
					break;
				case TextVerticalAlignmentEnum.Bottom:
					offset.Y = -(size.Y / 2);
					break;
			}
			;

			_sprite3D.Offset = offset;
		});
	}

	public override Node CreateGDNode()
	{
		return Globals.LoadNetworkedObjectScene(ClassName)!;
	}

	private void RefreshDisplayText()
	{
		string displayText = Services.FilterService.FilterShownText(_text);
		_label3D.Text = displayText;
		if (_useRichText) ApplyRichText();
	}

	public override void Init()
	{
		Services.FilterService.Loaded += RefreshDisplayText;
		_label3D = GDNode.GetNode<Label3D>("Label3D");
		_sprite3D = GDNode.GetNode<Sprite3D>("Sprite3D");
		_richLabel = GDNode.GetNode<RichTextLabel>("RichTextLabel");
		_richLabel.Visible = false;

		SetEnableRichTextViewport(false);

		Text = "Text";
		HorizontalAlignment = TextHorizontalAlignmentEnum.Center;
		VerticalAlignment = TextVerticalAlignmentEnum.Middle;
		FontSize = 16;
		Color = new(1, 1, 1);
		OutlineWidth = 0;
		OutlineColor = new(0, 0, 0);
		UseRichText = false;
		AlwaysOnTop = false;
		FixedSize = false;
		Visible = true;

		base.Init();
	}

	private void SetEnableRichTextViewport(bool to)
	{
		if (_prevRichTxtEnabled == to) return;
		_prevRichTxtEnabled = to;
		if (to)
		{
			_subViewport = new SubViewport() { TransparentBg = true, Msaa2D = Viewport.Msaa.Disabled };
			GDNode.AddChild(_subViewport, @internal: Node.InternalMode.Back);

			ApplyRichText();
			ApplyRichFontSize();
			ApplyRichColor();
			ApplyRichOutline();
			ApplyRichFont();

			_richLabel.Draw += RedrawRichText;
			_richLabel.Reparent(_subViewport);
			_richLabel.Visible = true;
			_richLabel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		}
		else
		{
			_richLabel.Draw -= RedrawRichText;
			_richLabel.Reparent(GDNode);
			_richLabel.Visible = false;
			_subViewport?.QueueFree();
			_subViewport = null;
		}
	}

	internal override void OnNodeSizeChanged(Vector3 newSize)
	{
		_label3D.Scale = newSize;
		_sprite3D.Scale = newSize;
		base.OnNodeSizeChanged(newSize);
	}

	public override void PreDelete()
	{
		Services.FilterService.Loaded -= RefreshDisplayText;
		base.PreDelete();
	}
}
