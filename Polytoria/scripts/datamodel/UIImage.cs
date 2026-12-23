// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Datamodel.Resources;
using Polytoria.Enums;
using System;

namespace Polytoria.Datamodel;

[Instantiable]
public partial class UIImage : UIField
{
	public TextureRect GDTextureRect = null!;

	private string _imageID = "";
	private ImageTypeEnum _imageType;
	private Vector2 _textureScale = Vector2.One;
	private Vector2 _textureOffset = Vector2.Zero;
	private Color _color = new(1, 1, 1, 1);
	private Texture2D? _loadedTexture;
	private ShaderMaterial? _shaderMaterial;

	private const string UV_SHADER = """
    shader_type canvas_item;
    uniform vec2 texture_scale = vec2(1.0, 1.0);
    uniform vec2 texture_offset = vec2(0.0, 0.0);
    uniform vec4 modulate_color : source_color = vec4(1.0, 1.0, 1.0, 1.0);

    void fragment() {
        vec2 uv = (UV * texture_scale) + texture_offset;
        COLOR = texture(TEXTURE, uv) * modulate_color;
    }
    """;

	[Editable, ScriptProperty, Export]
	public ImageAsset? Image
	{
		get;
		set
		{
			if (field != null && field != value)
			{
				field.ResourceLoaded -= OnResourceLoaded;
				field.UnlinkFrom(this);
			}

			field = value;

			SetToDefaultImage();

			if (field != null)
			{
				Loading = true;
				field.LinkTo(this);
				field.ResourceLoaded += OnResourceLoaded;

				if (field.IsResourceLoaded && field.Resource != null)
				{
					OnResourceLoaded(field.Resource);
				}
				else
				{
					field.QueueLoadResource();
				}
			}

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, NoSync, Attributes.Obsolete("Use Image instead"), CloneIgnore]
	public string ImageID
	{
		get => _imageID;
		set
		{
			_imageID = value;
			CreatePTImageAsset();
		}
	}

	[Editable, ScriptProperty, NoSync, Attributes.Obsolete("Use Image instead"), CloneIgnore]
	public ImageTypeEnum ImageType
	{
		get => _imageType;
		set
		{
			_imageType = value;
			CreatePTImageAsset();
		}
	}

	[Editable, ScriptProperty]
	public Vector2 TextureScale
	{
		get => _textureScale;
		set
		{
			if (_textureScale == value) return;
			_textureScale = value;
			ApplyTexture();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public Vector2 TextureOffset
	{
		get => _textureOffset;
		set
		{
			if (_textureOffset == value) return;
			_textureOffset = value;
			ApplyTexture();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public Color Color
	{
		get => _color;
		set
		{
			if (_color == value) return;
			_color = value;
			ApplyTexture();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public ImageStretchModeEnum StretchMode
	{
		get;
		set
		{
			field = value;
			GDTextureRect.StretchMode = value switch
			{
				ImageStretchModeEnum.Stretch => TextureRect.StretchModeEnum.Scale,
				ImageStretchModeEnum.Centered => TextureRect.StretchModeEnum.KeepAspectCentered,
				ImageStretchModeEnum.Covered => TextureRect.StretchModeEnum.KeepAspectCovered,
				_ => TextureRect.StretchModeEnum.Scale
			};
			OnPropertyChanged();
		}
	} = ImageStretchModeEnum.Stretch;

	[Editable, ScriptProperty, DefaultValue(TextureFilterEnum.Linear)]
	public TextureFilterEnum TextureFilter
	{
		get;
		set
		{
			field = value;
			GDTextureRect.TextureFilter = value switch
			{
				TextureFilterEnum.Nearest => CanvasItem.TextureFilterEnum.Nearest,
				TextureFilterEnum.NearestNoMipmaps => CanvasItem.TextureFilterEnum.Nearest,
				TextureFilterEnum.Linear => CanvasItem.TextureFilterEnum.Linear,
				TextureFilterEnum.LinearNoMipmaps => CanvasItem.TextureFilterEnum.Linear,
				_ => throw new IndexOutOfRangeException("Texture filter mode out of range"),
			};
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public bool FlipHorizontal
	{
		get;
		set
		{
			field = value;
			GDTextureRect.FlipH = value;
			OnPropertyChanged();
		}
	} = false;

	[Editable, ScriptProperty]
	public bool FlipVertical
	{
		get;
		set
		{
			field = value;
			GDTextureRect.FlipV = value;
			OnPropertyChanged();
		}
	} = false;

	[ScriptProperty]
	public bool Loading { get; private set; } = false;

	private void CreatePTImageAsset()
	{
		if (!uint.TryParse(_imageID, out uint result))
		{
			Image = null;
			return;
		}
		if (Image is PTImageAsset { IsDeleted: false } current && current.ImageType == _imageType && current.ImageID == result) return;

		PTImageAsset polyImg = New<PTImageAsset>();
		Image = polyImg;
		polyImg.ImageType = _imageType;
		polyImg.ImageID = result;
	}

	public override Node CreateGDNode()
	{
		return new TextureRect();
	}

	public override void InitGDNode()
	{
		GDTextureRect = (TextureRect)GDNode;
		GDTextureRect.ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize;
		base.InitGDNode();
	}

	public override void Init()
	{
		base.Init();
		IgnoreMouse = true;
		StretchMode = ImageStretchModeEnum.Stretch;
	}

	private void ApplyTexture()
	{
		if (_loadedTexture == null) return;

		if (_textureScale == Vector2.One && _textureOffset == Vector2.Zero)
		{
			GDTextureRect.Material = null;
			GDTextureRect.Texture = _loadedTexture;
			GDTextureRect.SelfModulate = _color;
			return;
		}

		if (_shaderMaterial == null)
		{
			Shader shader = new();
			shader.Code = UV_SHADER;
			_shaderMaterial = new ShaderMaterial();
			_shaderMaterial.Shader = shader;
		}

		_shaderMaterial.SetShaderParameter("texture_scale", _textureScale);
		_shaderMaterial.SetShaderParameter("texture_offset", _textureOffset);
		_shaderMaterial.SetShaderParameter("modulate_color", _color);
		GDTextureRect.SelfModulate = new Color(1, 1, 1, 1);
		GDTextureRect.Texture = _loadedTexture;
		GDTextureRect.TextureRepeat = CanvasItem.TextureRepeatEnum.Enabled;
		GDTextureRect.Material = _shaderMaterial;
	}

	private void SetToDefaultImage()
	{
		_loadedTexture = GD.Load<Texture2D>("res://assets/textures/client/ui/DefaultImage.png");
		ApplyTexture();
	}

	private void OnResourceLoaded(Resource tex)
	{
		if (IsDeleted || !GodotObject.IsInstanceValid(GDTextureRect)) return;
		_loadedTexture = (Texture2D)tex;
		ApplyTexture();
		Loading = false;
	}

	[ScriptEnum]
	public enum ImageStretchModeEnum
	{
		Stretch,
		Centered,
		Covered,
	}
}
