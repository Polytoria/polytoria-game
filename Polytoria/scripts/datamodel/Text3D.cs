// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Datamodel.Resources;
using Polytoria.Enums;
using Polytoria.Shared;

namespace Polytoria.Datamodel;

[Instantiable]
public sealed partial class Text3D : Dynamic
{
	private const float FontSizeConversion = 10.5f;

	private Label3D _label3D = null!;
	private RichTextLabel _richLabel = null!;
	private Sprite3D _sprite3D = null!;
	private SubViewport? _subViewport;

	private bool _prevRichTxtEnabled;

	[Editable, ScriptProperty]
	public string Text
	{
		get;
		set
		{
			field = value;
			RefreshDisplayText();
			RecomputeSize();
			OnPropertyChanged();
		}
	} = "";

	[Editable, ScriptProperty]
	public float FontSize
	{
		get;
		set
		{
			field = value;
			int setto = (int)(value * FontSizeConversion);
			_label3D.FontSize = setto;
			_richLabel.AddThemeFontSizeOverride("normal_font_size", setto);
			_richLabel.AddThemeFontSizeOverride("bold_font_size", setto);
			_richLabel.AddThemeFontSizeOverride("bold_italics_font_size", setto);
			_richLabel.AddThemeFontSizeOverride("italics_font_size", setto);
			_richLabel.AddThemeFontSizeOverride("mono_font_size", setto);
			RecomputeSize();
			OnPropertyChanged();
		}
	} = 16;

	[Editable, ScriptProperty]
	public Color Color
	{
		get => _label3D.Modulate;
		set
		{
			_richLabel.Modulate = value;
			_label3D.Modulate = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public int OutlineWidth
	{
		get;
		set
		{
			field = value;
			int setto = (int)(field * FontSizeConversion);
			_label3D.OutlineSize = setto;
			_richLabel.AddThemeConstantOverride("outline_size", setto);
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
			_label3D.OutlineModulate = value;
			_richLabel.AddThemeColorOverride("font_outline_color", value);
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
		get;
		set
		{
			field = value;

			switch (field)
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

			RecomputeSize();
			OnPropertyChanged();
		}
	} = TextHorizontalAlignmentEnum.Center;

	[Editable, ScriptProperty]
	public TextVerticalAlignmentEnum VerticalAlignment
	{
		get;
		set
		{
			field = value;

			switch (field)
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

			RecomputeSize();
			OnPropertyChanged();
		}
	} = TextVerticalAlignmentEnum.Middle;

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
			SetFontTo(null);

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

	[Editable, ScriptProperty, NoSync, Attributes.Obsolete("Use FontAsset instead"), CloneIgnore, SaveIgnore]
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
	} = BuiltInFontAsset.BuiltInTextFontPresetEnum.Montserrat;

	/// <summary>
	/// NOTE: This is experimental
	/// </summary>
	[Editable, ScriptProperty]
	public bool UseRichText
	{
		get;
		set
		{
			field = value;

			ApplyVisibleState();
			RecomputeSize();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue(false)]
	public bool Shaded
	{
		get;
		set
		{
			field = value;

			_label3D.Shaded = value;
			_sprite3D.Shaded = value;
			OnPropertyChanged();
		}
	} = false;

	[Editable, ScriptProperty, DefaultValue(false)]
	public bool AlwaysOnTop
	{
		get;
		set
		{
			field = value;

			_label3D.NoDepthTest = value;
			_sprite3D.NoDepthTest = value;
			OnPropertyChanged();
		}
	} = false;

	[Editable, ScriptProperty]
	public bool FixedSize
	{
		get;
		set
		{
			field = value;

			_label3D.FixedSize = value;
			_sprite3D.FixedSize = value;
			OnPropertyChanged();
		}
	} = false;

	[Editable, ScriptProperty]
	public bool Visible
	{
		get;
		set
		{
			field = value;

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
		if (f != null)
		{
			_richLabel.AddThemeFontOverride("normal_font", f);
			_richLabel.AddThemeFontOverride("mono_font", f);
		}
		RecomputeSize();
	}

	private void ApplyVisibleState()
	{
		SetEnableRichTextViewport(UseRichText);

		if (UseRichText)
		{
			_sprite3D.Texture = _subViewport?.GetTexture();
			_sprite3D.Visible = Visible;
			_label3D.Visible = false;
		}
		else
		{
			_label3D.Visible = Visible;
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
			switch (HorizontalAlignment)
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

			switch (VerticalAlignment)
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

			_sprite3D.Offset = offset;
		});
	}

	public override Node CreateGDNode()
	{
		return Globals.LoadNetworkedObjectScene(ClassName)!;
	}

	private void RefreshDisplayText()
	{
#if GODOT_IOS
			string displayText = Services.FilterService.Filter(Text);
			_label3D.Text = displayText;
			_richLabel.Text = displayText;
#else
		_label3D.Text = Text;
		_richLabel.Text = Text;
#endif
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
			_subViewport.RenderTargetUpdateMode = SubViewport.UpdateMode.WhenVisible;
			_richLabel.Reparent(_subViewport);
			_richLabel.Visible = true;
			_richLabel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		}
		else
		{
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
