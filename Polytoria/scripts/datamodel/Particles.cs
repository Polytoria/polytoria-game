// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Datamodel.Data;
using Polytoria.Datamodel.Resources;
using Polytoria.Enums;
using System;

#if CREATOR
using Polytoria.Creator.Spatial;
#endif

namespace Polytoria.Datamodel;

[Instantiable]
public sealed partial class Particles : Dynamic
{
	private const double AabbUpdateIntervalSec = 3;
	private GpuParticles3D _particles = null!;
	private ParticleProcessMaterial _particle = null!;

	private double _aabbUpdateTimer = Random.Shared.NextDouble() * AabbUpdateIntervalSec;


	private static QuadMesh? _quadMesh;
	private StandardMaterial3D _material = null!;

	private bool _paused;
	private float _speedScale = 1f;
	private float _previousSpeedScale = 1f;

	[Editable, ScriptProperty]
	public bool Playing
	{
		get => _particles.Emitting;
		set
		{
			if (value) Play();
			else Stop();
		}
	}

	[Editable, ScriptProperty, DefaultValue(1f)]
	public float SpeedScale
	{
		get => _speedScale;
		set
		{
			_speedScale = value;
			_particles.SpeedScale = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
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
			_material.AlbedoTexture = null;
			if (field != null)
			{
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

	[Editable, ScriptProperty, DefaultValue(TextureFilterEnum.Linear)]
	public TextureFilterEnum TextureFilter
	{
		get;
		set
		{
			field = value;
			_material.TextureFilter = value switch
			{
				TextureFilterEnum.Nearest => BaseMaterial3D.TextureFilterEnum.NearestWithMipmaps,
				TextureFilterEnum.NearestNoMipmaps => BaseMaterial3D.TextureFilterEnum.Nearest,
				TextureFilterEnum.Linear => BaseMaterial3D.TextureFilterEnum.LinearWithMipmaps,
				TextureFilterEnum.LinearNoMipmaps => BaseMaterial3D.TextureFilterEnum.Linear,
				_ => throw new IndexOutOfRangeException("Texture filter mode out of range"),
			};
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public ColorSeries Color
	{
		get;
		set
		{
			field = value;
			_particle.ColorRamp = value.ToGradientTexture1D();
			_particle.AlphaCurve = new CurveTexture() { Curve = value.ToAlphaCurve() };
			OnPropertyChanged();
		}
	} = new();

	[Editable, ScriptProperty]
	public NumberRange Lifetime
	{
		get;
		set
		{
			field = value;

			// Lifetime is the average of Min and Max
			_particles.Lifetime = (field.Min + field.Max) / 2f;

			// half the total spread
			_particle.LifetimeRandomness = (field.Max - field.Min) / 2f;

			OnPropertyChanged();
		}
	} = new() { Min = 0.5f, Max = 1f };

	[Editable, ScriptProperty, ScriptLegacyProperty("MaxParticles")]
	public int Amount
	{
		get;
		set
		{
			field = value;
			_particles.Amount = value;
			OnPropertyChanged();
		}
	} = 8;

	[Editable, ScriptProperty]
	public float Explosiveness
	{
		get;
		set
		{
			field = value;
			_particles.Explosiveness = value;
			OnPropertyChanged();
		}
	} = 0;

	[Editable, ScriptProperty]
	public Vector3 Gravity
	{
		get;
		set
		{
			field = value;
			_particle.Gravity = field;

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public Vector3 VelocityDirection
	{
		get;
		set
		{
			field = value;

			_particle.Direction = field;

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public NumberRange InitialVelocity
	{
		get;
		set
		{
			field = value;

			_particle.InitialVelocityMin = field.Min;
			_particle.InitialVelocityMax = field.Max;

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public NumberRange StartRotation
	{
		get;
		set
		{
			field = value;

			_particle.AngleMin = field.Min;
			_particle.AngleMax = field.Max;

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public NumberRange AngularVelocity
	{
		get;
		set
		{
			field = value;

			_particle.AngularVelocityMin = field.Min;
			_particle.AngularVelocityMax = field.Max;

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public NumberSeries AngularVelocityOverLifetime
	{
		get;
		set
		{
			field = value;
			_particle.AngularVelocityCurve = value.ToCurveTexture();
			OnPropertyChanged();
		}
	} = new(0f, 0f);

	[Editable, ScriptProperty]
	public NumberRange LinearAcceleration
	{
		get;
		set
		{
			field = value;

			_particle.LinearAccelMin = field.Min;
			_particle.LinearAccelMax = field.Max;

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public NumberSeries LinearAccelerationOverLifetime
	{
		get;
		set
		{
			field = value;
			_particle.LinearAccelCurve = value.ToCurveTexture();
			OnPropertyChanged();
		}
	} = new(0f, 0f);

	[Editable, ScriptProperty]
	public NumberRange RadialAcceleration
	{
		get;
		set
		{
			field = value;

			_particle.RadialAccelMin = field.Min;
			_particle.RadialAccelMax = field.Max;

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public NumberSeries RadialAccelerationOverLifetime
	{
		get;
		internal set
		{
			field = value;
			_particle.RadialAccelCurve = value.ToCurveTexture();
			OnPropertyChanged();
		}
	} = new(0f, 0f);

	[Editable, ScriptProperty]
	public NumberRange TangentialAcceleration
	{
		get;
		set
		{
			field = value;

			_particle.TangentialAccelMin = field.Min;
			_particle.TangentialAccelMax = field.Max;

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public NumberSeries TangentialAccelerationOverLifetime
	{
		get;
		internal set
		{
			field = value;
			_particle.TangentialAccelCurve = value.ToCurveTexture();
			OnPropertyChanged();
		}
	} = new(0f, 0f);

	[Editable, ScriptProperty]
	public NumberRange OrbitalVelocity
	{
		get;
		set
		{
			field = value;

			_particle.OrbitVelocityMin = field.Min;
			_particle.OrbitVelocityMax = field.Max;

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public NumberSeries OrbitalVelocityOverLifetime
	{
		get;
		internal set
		{
			field = value;
			_particle.OrbitVelocityCurve = value.ToCurveTexture();
			OnPropertyChanged();
		}
	} = new(0f, 0f);

	[Editable, ScriptProperty]
	public NumberRange Damping
	{
		get;
		set
		{
			field = value;

			_particle.DampingMin = field.Min;
			_particle.DampingMax = field.Max;

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public NumberSeries DampingOverLifetime
	{
		get;
		internal set
		{
			field = value;
			_particle.DampingCurve = value.ToCurveTexture();
			OnPropertyChanged();
		}
	} = new(0f, 0f);

	[Editable, ScriptProperty]
	public NumberRange ScaleOverVelocity
	{
		get;
		set
		{
			field = value;

			_particle.ScaleOverVelocityMin = field.Min;
			_particle.ScaleOverVelocityMax = field.Max;

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public NumberSeries ScaleOverVelocityCurve
	{
		get;
		internal set
		{
			field = value;

			bool allZero = true;
			float[] vals = value.GetValues();
			for (int i = 0; i < vals.Length; i++)
			{
				if (vals[i] != 0f)
				{
					allZero = false;
					break;
				}
			}

			_particle.ScaleOverVelocityCurve = allZero ? null : value.ToCurveTexture();

			OnPropertyChanged();
		}
	} = new(1f, 1f);

	[Editable, ScriptProperty]
	public bool TurbulenceEnabled
	{
		get;
		set
		{
			field = value;
			_particle.TurbulenceEnabled = field;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public NumberRange TurbulenceInfluence
	{
		get;
		set
		{
			field = value;

			_particle.TurbulenceInfluenceMin = field.Min;
			_particle.TurbulenceInfluenceMax = field.Max;

			OnPropertyChanged();
		}
	} = new(0.1f, 0.1f);

	[Editable, ScriptProperty]
	public NumberSeries TurbulenceOverLifetime
	{
		get;
		internal set
		{
			field = value;
			_particle.TurbulenceInfluenceOverLife = value.ToCurveTexture();
			OnPropertyChanged();
		}
	} = new(0f, 0f);

	[Editable, ScriptProperty]
	public float TurbulenceNoiseScale
	{
		get;
		set
		{
			field = value;
			_particle.TurbulenceNoiseScale = field;
			OnPropertyChanged();
		}
	} = 9f;

	[Editable, ScriptProperty]
	public float TurbulenceNoiseStrength
	{
		get;
		set
		{
			field = value;
			_particle.TurbulenceNoiseStrength = field;
			OnPropertyChanged();
		}
	} = 1f;

	[Editable, ScriptProperty]
	public Vector3 TurbulenceNoiseSpeed
	{
		get;
		set
		{
			field = value;
			_particle.TurbulenceNoiseSpeed = field;
			OnPropertyChanged();
		}
	} = new();

	[Editable, ScriptProperty]
	public float Spread
	{
		get;
		set
		{
			field = value;

			_particle.Spread = Mathf.Clamp(field, 0, 180);

			OnPropertyChanged();
		}
	} = 45;

	[Editable, ScriptProperty]
	public float Flatness
	{
		get;
		set
		{
			field = value;

			_particle.Flatness = Mathf.Clamp(field, 0, 1);

			OnPropertyChanged();
		}
	} = 0;

	[Editable, ScriptProperty]
	public NumberRange Scale
	{
		get;
		set
		{
			field = value;

			_particle.ScaleMin = field.Min;
			_particle.ScaleMax = field.Max;

			OnPropertyChanged();
		}
	} = new(1f, 1f);

	[Editable, ScriptProperty]
	public NumberSeries ScaleOverLifetime
	{
		get;
		set
		{
			field = value;

			bool allZero = true;
			float[] vals = value.GetValues();
			for (int i = 0; i < vals.Length; i++)
			{
				if (vals[i] != 0f)
				{
					allZero = false;
					break;
				}
			}

			_particle.ScaleCurve = allZero ? null : value.ToCurveTexture();

			OnPropertyChanged();
		}
	} = new(1f, 1f);

	[Editable, ScriptProperty]
	public NumberRange HueVariation
	{
		get;
		set
		{
			field = value;

			_particle.HueVariationMin = field.Min;
			_particle.HueVariationMax = field.Max;

			OnPropertyChanged();
		}
	} = new(0f, 0f);

	[Editable, ScriptProperty]
	public BlendModeEnum BlendMode
	{
		get;
		set
		{
			field = value;
			_material.BlendMode = field switch
			{
				BlendModeEnum.Mix => StandardMaterial3D.BlendModeEnum.Mix,
				BlendModeEnum.Add => StandardMaterial3D.BlendModeEnum.Add,
				BlendModeEnum.Subtract => StandardMaterial3D.BlendModeEnum.Sub,
				BlendModeEnum.Multiply => StandardMaterial3D.BlendModeEnum.Mul,
				_ => StandardMaterial3D.BlendModeEnum.Mix,
			};
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public bool Shaded
	{
		get;
		set
		{
			field = value;
			_material.ShadingMode =
				field ? BaseMaterial3D.ShadingModeEnum.PerPixel : BaseMaterial3D.ShadingModeEnum.Unshaded;
			OnPropertyChanged();
		}
	} = true;

	[Editable, ScriptProperty]
	public ParticleEmissionShapeEnum EmissionShape
	{
		get;
		set
		{
			field = value;

			_particle.EmissionShape = field switch
			{
				ParticleEmissionShapeEnum.Sphere => ParticleProcessMaterial.EmissionShapeEnum.Sphere,
				ParticleEmissionShapeEnum.SphereSurface => ParticleProcessMaterial.EmissionShapeEnum.SphereSurface,
				ParticleEmissionShapeEnum.Box => ParticleProcessMaterial.EmissionShapeEnum.Box,
				ParticleEmissionShapeEnum.Ring => ParticleProcessMaterial.EmissionShapeEnum.Ring,
				_ => ParticleProcessMaterial.EmissionShapeEnum.Point,
			};

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public Vector3 EmissionShapeScale
	{
		get;
		set
		{
			field = value;
			_particle.EmissionShapeScale = field;

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public ParticleSimulationSpaceEnum SimulationSpace
	{
		get;
		set
		{
			field = value;
			_particles.LocalCoords = field == ParticleSimulationSpaceEnum.Local;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public ParticleOrientationEnum Orientation
	{
		get;
		set
		{
			field = value;

			_material.BillboardMode = field switch
			{
				ParticleOrientationEnum.FaceCamera => BaseMaterial3D.BillboardModeEnum.Particles,
				ParticleOrientationEnum.FaceCameraFixedY => BaseMaterial3D.BillboardModeEnum.FixedY,
				_ => BaseMaterial3D.BillboardModeEnum.Disabled,
			};

			OnPropertyChanged();
		}
	}

	[ScriptProperty]
	public bool IsPlaying => _particles.Emitting && !_paused;

	[ScriptProperty]
	public bool IsPaused => _paused;

	[ScriptProperty]
	public bool IsStopped => !_particles.Emitting && !_paused;

	private void OnResourceLoaded(Resource tex)
	{
		_material.AlbedoTexture = (Texture2D)tex;
	}

	public override void Init()
	{
#if CREATOR
		GDNode.AddChild(new SpatialIcon(ClassName), @internal: Node.InternalMode.Back);
#endif
		base.Init();
		_particle = new();
		GDNode3D.AddChild(_particles = new() { ProcessMaterial = _particle }, false, Node.InternalMode.Front);
		_material = new() { VertexColorUseAsAlbedo = true, VertexColorIsSrgb = true, Transparency = BaseMaterial3D.TransparencyEnum.Alpha };

		_material.BillboardKeepScale = true;
		_material.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;

		_particles.MaterialOverride = _material;
		_particles.DrawPass1 = _quadMesh ??= new();

		// Workaround for triggering particles to play even if they're not visible
		_particles.VisibilityAabb = new Aabb().Grow(1000000);
		SetProcess(true);
	}

	internal override void OnNodeSizeChanged(Vector3 newSize)
	{
		_particles.Scale = newSize;
		base.OnNodeSizeChanged(newSize);
	}

	public override void InitOverrides()
	{
		Shaded = true;
		Image = null;
		Amount = 8;
		Color = new();
		Spread = 45;
		Flatness = 0;
		VelocityDirection = new(1, 0, 0);
		InitialVelocity = new() { Min = 0f, Max = 0f };
		Gravity = new(0, -9.8f, 0);
		Lifetime = new() { Min = 1f, Max = 1f };
		Scale = new() { Min = 1f, Max = 1f };
		HueVariation = new() { Min = 0f, Max = 0f };
		SimulationSpace = ParticleSimulationSpaceEnum.Local;
		EmissionShape = ParticleEmissionShapeEnum.Point;
		EmissionShapeScale = Vector3.One;
		BlendMode = BlendModeEnum.Mix;
		Orientation = ParticleOrientationEnum.FaceCamera;
		ScaleOverLifetime = new(1f, 1f);
		ScaleOverVelocityCurve = new(1f, 1f);
		base.InitOverrides();
	}

	public override void Process(double delta)
	{
		_aabbUpdateTimer += delta;
		if (_aabbUpdateTimer >= AabbUpdateIntervalSec)
		{
			_aabbUpdateTimer = 0;
			UpdateVisibilityAabb();
		}
		base.Process(delta);
	}

	private void UpdateVisibilityAabb()
	{
		if (RenderingServer.GetCurrentRenderingMethod() == "gl_compatibility") return;
		if (IsHidden || !_particles.Emitting || !_particles.IsVisibleInTree()) return;
		Aabb captured = _particles.CaptureAabb();
		if (captured.Size != Vector3.Zero)
			// Double the size
			_particles.VisibilityAabb = new Aabb(captured.Position - captured.Size * 0.5f, captured.Size * 2f);
	}

	[ScriptMethod]
	public void Play()
	{
		_paused = false;
		SpeedScale = _previousSpeedScale <= 0 ? 1f : _previousSpeedScale;
		_particles.Emitting = true;
		OnPropertyChanged(nameof(Playing));
	}

	[ScriptMethod]
	public void Pause()
	{
		if (_paused) return;

		_previousSpeedScale = _speedScale;
		SpeedScale = 0f;
		_paused = true;
	}

	[ScriptMethod]
	public void Stop()
	{
		_paused = false;
		SpeedScale = _previousSpeedScale <= 0 ? 1f : _previousSpeedScale;
		_particles.Emitting = false;
		OnPropertyChanged(nameof(Playing));
	}

	[ScriptMethod]
	public void Clear()
	{
		bool wasEmitting = _particles.Emitting;
		_particles.Restart();
		_particles.Emitting = wasEmitting && !_paused;
	}

	[ScriptMethod]
	public void Emit(int count)
	{
		Rpc(nameof(NetEmit), count);
	}

	[NetRpc(Networking.AuthorityMode.Authority, CallLocal = true, TransferMode = Networking.TransferMode.Reliable)]
	private void NetEmit(int count)
	{
		GpuParticles3D temp = (GpuParticles3D)_particles.Duplicate();
		GDNode.AddChild(temp, @internal: Node.InternalMode.Back);
		temp.Amount = count;
		temp.Explosiveness = 1;
		temp.OneShot = true;
		temp.Emitting = true;

		void finishEmit()
		{
			temp.Finished -= finishEmit;
			temp.QueueFree();
		}

		temp.Finished += finishEmit;
	}

	[ScriptEnum]
	public enum ParticleSimulationSpaceEnum
	{
		Local,
		World
	}

	[ScriptEnum]
	public enum ParticleEmissionShapeEnum
	{
		Point,
		Sphere,
		SphereSurface,
		Box,
		Ring
	}

	[ScriptEnum]
	public enum ParticleOrientationEnum
	{
		FaceCamera,
		FaceCameraFixedY
	}
}
