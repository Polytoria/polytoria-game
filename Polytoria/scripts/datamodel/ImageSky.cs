// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Datamodel.Resources;
using Polytoria.Enums;

namespace Polytoria.Datamodel;

[Instantiable]
public sealed partial class ImageSky : Sky
{
	private readonly Texture2D _empty = GD.Load<Texture2D>("res://assets/textures/empty.png");
	private static readonly Shader _linearShader = GD.Load<Shader>("res://resources/shaders/imagesky_linear.gdshader");
	private static readonly Shader _nearestShader = GD.Load<Shader>("res://resources/shaders/imagesky_nearest.gdshader");

	private TextureFilterEnum _textureFilter = TextureFilterEnum.Linear;

	[Editable, ScriptProperty]
	public ImageAsset? TopImage
	{
		get;
		set
		{
			if (field != null && field != value)
			{
				field.ResourceLoaded -= OnTopImageLoaded;
				field.UnlinkFrom(this);
			}

			field = value;
			OnTopImageLoaded(null);
			if (field != null)
			{
				field.LinkTo(this);
				field.ResourceLoaded += OnTopImageLoaded;
				if (field.IsResourceLoaded && field.Resource != null)
				{
					OnTopImageLoaded(field.Resource);
				}
				else
				{
					field.QueueLoadResource();
				}
			}

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public ImageAsset? BottomImage
	{
		get;
		set
		{
			if (field != null && field != value)
			{
				field.ResourceLoaded -= OnBottomImageLoaded;
				field.UnlinkFrom(this);
			}

			field = value;
			OnBottomImageLoaded(null);
			if (field != null)
			{
				field.LinkTo(this);
				field.ResourceLoaded += OnBottomImageLoaded;
				if (field.IsResourceLoaded && field.Resource != null)
				{
					OnBottomImageLoaded(field.Resource);
				}
				else
				{
					field.QueueLoadResource();
				}
			}

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public ImageAsset? LeftImage
	{
		get;
		set
		{
			if (field != null && field != value)
			{
				field.ResourceLoaded -= OnLeftImageLoaded;
				field.UnlinkFrom(this);
			}

			field = value;
			OnLeftImageLoaded(null);
			if (field != null)
			{
				field.LinkTo(this);
				field.ResourceLoaded += OnLeftImageLoaded;
				if (field.IsResourceLoaded && field.Resource != null)
				{
					OnLeftImageLoaded(field.Resource);
				}
				else
				{
					field.QueueLoadResource();
				}
			}

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public ImageAsset? RightImage
	{
		get;
		set
		{
			if (field != null && field != value)
			{
				field.ResourceLoaded -= OnRightImageLoaded;
				field.UnlinkFrom(this);
			}

			field = value;
			OnRightImageLoaded(null);
			if (field != null)
			{
				field.LinkTo(this);
				field.ResourceLoaded += OnRightImageLoaded;
				if (field.IsResourceLoaded && field.Resource != null)
				{
					OnRightImageLoaded(field.Resource);
				}
				else
				{
					field.QueueLoadResource();
				}
			}

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public ImageAsset? FrontImage
	{
		get;
		set
		{
			if (field != null && field != value)
			{
				field.ResourceLoaded -= OnFrontImageLoaded;
				field.UnlinkFrom(this);
			}

			field = value;
			OnFrontImageLoaded(null);
			if (field != null)
			{
				field.LinkTo(this);
				field.ResourceLoaded += OnFrontImageLoaded;
				if (field.IsResourceLoaded && field.Resource != null)
				{
					OnFrontImageLoaded(field.Resource);
				}
				else
				{
					field.QueueLoadResource();
				}
			}

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public ImageAsset? BackImage
	{
		get;
		set
		{
			if (field != null && field != value)
			{
				field.ResourceLoaded -= OnBackImageLoaded;
				field.UnlinkFrom(this);
			}

			field = value;
			OnBackImageLoaded(null);
			if (field != null)
			{
				field.LinkTo(this);
				field.ResourceLoaded += OnBackImageLoaded;
				if (field.IsResourceLoaded && field.Resource != null)
				{
					OnBackImageLoaded(field.Resource);
				}
				else
				{
					field.QueueLoadResource();
				}
			}

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public TextureFilterEnum TextureFilter
	{
		get => _textureFilter;
		set
		{
			_textureFilter = value;
			RebuildMaterial();
			Root.Lighting.ApplySky(this);
			OnPropertyChanged();
		}
	}

	[Editable, Obsolete("Use Image instead"), NoSync, ScriptLegacyProperty(nameof(TopId))]
	public int TopId
	{
		get;
		set
		{
			field = value;
			TopImage = Root.Assets.NewPTImage((uint)value);
			OnPropertyChanged();
		}
	} = 14168;

	[Editable, Obsolete("Use Image instead"), NoSync, ScriptLegacyProperty(nameof(BottomId))]
	public int BottomId
	{
		get;
		set
		{
			field = value;
			BottomImage = Root.Assets.NewPTImage((uint)value);
			OnPropertyChanged();
		}
	} = 14166;

	[Editable, Obsolete("Use Image instead"), NoSync, ScriptLegacyProperty(nameof(LeftId))]
	public int LeftId
	{
		get;
		set
		{
			field = value;
			LeftImage = Root.Assets.NewPTImage((uint)value);
			OnPropertyChanged();
		}
	} = 14154;

	[Editable, Obsolete("Use Image instead"), NoSync, ScriptLegacyProperty(nameof(RightId))]
	public int RightId
	{
		get;
		set
		{
			field = value;
			RightImage = Root.Assets.NewPTImage((uint)value);
			OnPropertyChanged();
		}
	} = 14155;

	[Editable, Obsolete("Use Image instead"), NoSync, ScriptLegacyProperty(nameof(FrontId))]
	public int FrontId
	{
		get;
		set
		{
			field = value;
			FrontImage = Root.Assets.NewPTImage((uint)value);
			OnPropertyChanged();
		}
	} = 14153;

	[Editable, Obsolete("Use Image instead"), NoSync, ScriptLegacyProperty(nameof(BackId))]
	public int BackId
	{
		get;
		set
		{
			field = value;
			BackImage = Root.Assets.NewPTImage((uint)value);
			OnPropertyChanged();
		}
	} = 14151;

	private void OnTopImageLoaded(Resource? resource)
	{
		_mat.SetShaderParameter("top", (Texture2D?)resource ?? _empty);
	}

	private void OnBottomImageLoaded(Resource? resource)
	{
		_mat.SetShaderParameter("bottom", (Texture2D?)resource ?? _empty);
	}

	private void OnLeftImageLoaded(Resource? resource)
	{
		_mat.SetShaderParameter("left", (Texture2D?)resource ?? _empty);
	}

	private void OnRightImageLoaded(Resource? resource)
	{
		_mat.SetShaderParameter("right", (Texture2D?)resource ?? _empty);
	}

	private void OnFrontImageLoaded(Resource? resource)
	{
		_mat.SetShaderParameter("front", (Texture2D?)resource ?? _empty);
	}

	private void OnBackImageLoaded(Resource? resource)
	{
		_mat.SetShaderParameter("back", (Texture2D?)resource ?? _empty);
	}

	private ShaderMaterial _mat = null!;

	private void RebuildMaterial()
	{
		var shader = _textureFilter is TextureFilterEnum.Nearest || _textureFilter is TextureFilterEnum.NearestNoMipmaps ? _nearestShader : _linearShader;
		_mat = new() { Shader = shader };
		SkyMaterial = _mat;
		ApplyTextures();
	}

	private void ApplyTextures()
	{
		_mat.SetShaderParameter("top", (Texture2D?)(TopImage?.Resource) ?? _empty);
		_mat.SetShaderParameter("bottom", (Texture2D?)(BottomImage?.Resource) ?? _empty);
		_mat.SetShaderParameter("left", (Texture2D?)(LeftImage?.Resource) ?? _empty);
		_mat.SetShaderParameter("right", (Texture2D?)(RightImage?.Resource) ?? _empty);
		_mat.SetShaderParameter("front", (Texture2D?)(FrontImage?.Resource) ?? _empty);
		_mat.SetShaderParameter("back", (Texture2D?)(BackImage?.Resource) ?? _empty);
	}

	public override void Init()
	{
		RebuildMaterial();
		base.Init();
	}
}
