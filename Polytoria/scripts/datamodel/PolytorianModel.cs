// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Datamodel.Resources;
using Polytoria.Networking;
using Polytoria.Schemas.API;
using Polytoria.Scripting;
using Polytoria.Shared;
using Polytoria.Shared.Misc;
using Polytoria.Utils;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Polytoria.Datamodel;

[Instantiable]
public sealed partial class PolytorianModel : CharacterModel
{
	private const double NetLookBlendUpdateInterval = 0.1;
	private double _lastNetUpdateTime = 0.0;

	private static readonly BoxShape3D _collisionBox = new() { Size = new(2f, 5.8f, 1f) };
	internal Node3D? CollisionPivot;
	internal CollisionShape3D? CollisionShape;
	private Physical? _oldPhyParent;

	internal MeshInstance3D HeadMeshInstance = null!;
	internal MeshInstance3D TorsoMeshInstance = null!;
	internal MeshInstance3D LeftArmMeshInstance = null!;
	internal MeshInstance3D RightArmMeshInstance = null!;
	internal MeshInstance3D LeftLegMeshInstance = null!;
	internal MeshInstance3D RightLegMeshInstance = null!;
	internal Node3D Pivot = null!;

	private const float BlendSpeed = 5f;
	private const float LookBlendSpeed = 15f;
	private static readonly Color _defaultBodyColor = Colors.White;

	private const int ClothingWidth = 1024;
	private const int ClothingHeight = 1024;
	private const Image.Format ClothingFormat = Image.Format.Rgba8;
	private static readonly Rect2I _clothingRect = new(0, 0, ClothingWidth, ClothingHeight);

	private int _loadAppearanceCount = 0;

	private const string SkeletonPath = "Character/Poly/Skeleton3D";
	internal Skeleton3D Skeleton = null!;
	internal AnimationTree AnimTree = null!;
	private VisibleOnScreenNotifier3D? _screenNotifier;
	private bool _isOnScreen;
	private double _skippedAnimTime;
	private bool _advancesAnimTree;

	private const double AnimRateCheckInterval = 0.25;
	private const double ServerAnimInterval = 0.09;
	private double _animInterval;
	// Random so that characters don't all update in the same frame
	private double _animRateCheckIn = Random.Shared.NextDouble() * AnimRateCheckInterval;
	private bool _attachmentRequested;

	private static readonly Shader _limbShader = GD.Load<Shader>("res://resources/shaders/character/limb.gdshader");
	private static readonly Shader _transparentLimbShader = GD.Load<Shader>("res://resources/shaders/character/limb_transparent.gdshader");
	private static readonly Texture2D _defaultFace = GD.Load<Texture2D>("res://assets/textures/client/character/DefaultFace.png");
	private static readonly StringName _albedoParam = "albedo";
	private static readonly StringName _albedoTexParam = "albedo_texture";
	private static readonly StringName[] _clothLayerParams = ["cloth_layer_1", "cloth_layer_2", "cloth_layer_3", "cloth_layer_4"];

	private ImageAsset? _faceImage;
	private MeshAsset? _bodyMesh;
	private readonly ShaderMaterial _headMat = new() { Shader = _limbShader };
	private readonly ShaderMaterial _torsoMat = new() { Shader = _limbShader };
	private readonly ShaderMaterial _leftArmMat = new() { Shader = _limbShader };
	private readonly ShaderMaterial _rightArmMat = new() { Shader = _limbShader };
	private readonly ShaderMaterial _leftLegMat = new() { Shader = _limbShader };
	private readonly ShaderMaterial _rightLegMat = new() { Shader = _limbShader };
	private ShaderMaterial[] LimbMats => [_torsoMat, _leftArmMat, _rightArmMat, _leftLegMat, _rightLegMat];
	private const string RagdollScene = "res://scenes/datamodel/PolytorianRagdoll.tscn";
	private PhysicalBoneSimulator3D? _lastPhysicalBoneSim = null!;

	// Indexed by CharacterModelBlendEnum
	private static readonly StringName[] _blendParams =
	[
		"parameters/Sit/blend_amount",
		"parameters/GearHold_L/blend_amount",
		"parameters/GearHold_R/blend_amount",
		"parameters/LookXAdd/add_amount",
		"parameters/LookYAdd/add_amount",
	];
	private readonly float[] _blendTargets = new float[_blendParams.Length];
	private readonly float[] _appliedBlends = new float[_blendParams.Length];

	private static readonly StringName _timeScaleParam = "parameters/TimeScale/scale";
	private float? _appliedSpeed;

	private static readonly StringName _idleCondition = "parameters/StateMachine/conditions/idle";
	private static readonly StringName _movingCondition = "parameters/StateMachine/conditions/moving";
	private static readonly StringName _notMovingCondition = "parameters/StateMachine/conditions/not_moving";
	private static readonly StringName _jumpingCondition = "parameters/StateMachine/conditions/jumping";
	private static readonly StringName _climbingCondition = "parameters/StateMachine/conditions/climbing";
	private static readonly StringName _notClimbingCondition = "parameters/StateMachine/conditions/not_climbing";
	private static readonly StringName _walkingCondition = "parameters/StateMachine/WalkRun/conditions/walking";
	private static readonly StringName _runningCondition = "parameters/StateMachine/WalkRun/conditions/running";

	private int _toBeLoadedCount = 0;
	private bool _faceLoaded = false;
	private float _lastLookBlendX = 0;
	private float _lastLookBlendY = 0;
	private bool _faceOverrided = false;
	private bool _bodyOverrided = false;
	private readonly Dictionary<CharacterAttachmentEnum, Dynamic> _attachmentEnumToDyn = [];
	private PackedScene? _bodyPkScene;
	private bool _updateClothDirty = false;

	private readonly record struct AttachmentPoint(string Bone, string Name, Transform3D Offset);
	private static readonly Dictionary<CharacterAttachmentEnum, AttachmentPoint> _attachmentPoints = new()
	{
		[CharacterAttachmentEnum.Head] = new("Head_2", "HeadAttachment", new(0.9999999f, -4.4408974e-16f, 3.5527137e-15f, 6.661337e-16f, 0.99999976f, 0, 0, 0, 0.99999994f, 0, 1, 0)),
		[CharacterAttachmentEnum.UpperTorso] = new("UpperTorso", "UpperTorsoAttachment", new(0.99999994f, 4.3368077e-19f, -1.1657349e-15f, -4.3368084e-19f, 0.99999976f, -1.21159585e-17f, 1.1657349e-15f, 1.2115957e-17f, 0.99999994f, 3.713621e-09f, 1.5146804f, 9.787074e-12f)),
		[CharacterAttachmentEnum.LowerTorso] = new("LowerTorso", "LowerTorsoAttachment", new(0.99999994f, -1.3552524e-20f, -4.718448e-15f, 1.3552526e-20f, 0.99999976f, -1.30172015e-17f, 4.718448e-15f, 1.3017199e-17f, 0.99999994f, 7.450431e-09f, 0.4131713f, 6.4939443e-12f)),
		[CharacterAttachmentEnum.ShoulderLeft] = new("UpperArm.L", "LeftShoulderAttachment", new(3.2722954e-05f, 0.0052844277f, 0.999986f, 0.99998087f, -0.0061898483f, -1.2503131e-08f, 0.006189764f, 0.9999666f, -0.0052845296f, 0.0001679038f, 0.059589665f, 0.031754337f)),
		[CharacterAttachmentEnum.ShoulderRight] = new("UpperArm.R", "RightShoulderAttachment", new(3.2722957e-05f, -0.0052844575f, -0.999986f, -0.999981f, -0.0061898786f, -1.2160905e-08f, -0.0061897947f, 0.9999667f, -0.0052845594f, -0.00016790692f, 0.059589434f, 0.03175338f)),
		[CharacterAttachmentEnum.ElbowLeft] = new("LowerArm.L", "LeftElbowAttachment", new(0, -5.9604634e-08f, 0.99999994f, 1, -5.9604634e-08f, -3.5527133e-15f, 5.9604645e-08f, 0.9999998f, 5.960464e-08f, 1.0420942e-07f, -0.27169204f, 0.043510437f)),
		[CharacterAttachmentEnum.ElbowRight] = new("LowerArm.R", "RightElbowAttachment", new(0, 5.960463e-08f, -0.99999994f, -1, 5.960463e-08f, 3.5527135e-15f, 5.9604645e-08f, 0.99999976f, 5.9604638e-08f, 6.183982e-07f, -0.2716925f, 0.043510437f)),
		[CharacterAttachmentEnum.HandLeft] = new("Hand.L", "LeftHandAttachment", new(0.060304303f, 0.23175763f, 0.97090256f, 0.9677746f, -0.25181875f, -4.1950234e-08f, 0.24449149f, 0.9396148f, -0.23947483f, -0.022497147f, 1.0546184f, -0.09121002f)),
		[CharacterAttachmentEnum.HandRight] = new("Hand.R", "RightHandAttachment", new(0.060304437f, -0.23175769f, -0.97090244f, -0.9677746f, -0.25181872f, -1.550449e-07f, -0.24449147f, 0.93961465f, -0.23947492f, 0.022496456f, 1.0546179f, -0.09121032f)),
		[CharacterAttachmentEnum.LegLeft] = new("UpperLeg.L", "LeftLegAttachment", new(0.99880797f, 0.047052328f, -0.012287007f, 0.04751406f, -0.9980477f, 0.040503506f, -0.010357185f, -0.041039456f, -0.9991011f, 0.06109222f, 0.43303087f, 0.01680324f)),
		[CharacterAttachmentEnum.LegRight] = new("UpperLeg.R", "RightLegAttachment", new(0.99880797f, -0.04705234f, 0.01228691f, -0.047514062f, -0.99804765f, 0.040503506f, 0.010357087f, -0.04103945f, -0.99910116f, -0.06109216f, 0.43303087f, 0.016803287f)),
		[CharacterAttachmentEnum.KneeLeft] = new("LowerLeg.L", "LeftKneeAttachment", new(0.99906194f, 0.022746671f, -0.036602452f, 0.02144924f, -0.9991399f, -0.03545249f, -0.037377212f, 0.03463451f, -0.99869794f, -0.054274112f, 0.17396529f, 0.11198425f)),
		[CharacterAttachmentEnum.KneeRight] = new("LowerLeg.R", "RightKneeAttachment", new(0.9990619f, -0.022746667f, 0.036602363f, -0.021449242f, -0.9991398f, -0.035452493f, 0.03737712f, 0.03463451f, -0.998698f, 0.0542742f, 0.173966f, 0.11198423f)),
	};

	public PhysicalBone3D? VelocityPhysicalBone;

	[Editable, ScriptProperty, Export, SyncVar]
	public Color HeadColor
	{
		get => MatGetAlbedo(_headMat);
		set
		{
			MatSetAlbedo(_headMat, value);
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, SyncVar]
	public Color TorsoColor
	{
		get => MatGetAlbedo(_torsoMat);
		set
		{
			MatSetAlbedo(_torsoMat, value);
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, SyncVar]
	public Color LeftArmColor
	{
		get => MatGetAlbedo(_leftArmMat);
		set
		{
			MatSetAlbedo(_leftArmMat, value);
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, SyncVar]
	public Color RightArmColor
	{
		get => MatGetAlbedo(_rightArmMat);
		set
		{
			MatSetAlbedo(_rightArmMat, value);
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, SyncVar]
	public Color LeftLegColor
	{
		get => MatGetAlbedo(_leftLegMat);
		set
		{
			MatSetAlbedo(_leftLegMat, value);
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, SyncVar]
	public Color RightLegColor
	{
		get => MatGetAlbedo(_rightLegMat);
		set
		{
			MatSetAlbedo(_rightLegMat, value);
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, NoSync, Attributes.Obsolete("Use FaceImage instead"), CloneIgnore]
	public int FaceID
	{
		get => (int)((_faceImage is PTImageAsset polyImg) ? polyImg.ImageID : 0);
		set
		{
			if (value == 0) { FaceImage = null; return; }
			PTImageAsset imgAsset = new();
			FaceImage = imgAsset;
			imgAsset.ImageID = (uint)value;
		}
	}

	[Editable, ScriptProperty, SyncVar]
	public ImageAsset? FaceImage
	{
		get => _faceImage;
		set
		{
			ResourceAsset.Assign(ref _faceImage, value, this, OnFaceLoaded);

			// Clear current face
			_headMat.SetShaderParameter(_albedoTexParam, new());
			if (_faceImage != null)
			{
				_faceOverrided = true;
				_faceLoaded = false;
				AddLoadCount();

				if (_faceImage.IsResourceLoaded && _faceImage.Resource != null)
				{
					OnFaceLoaded(_faceImage.Resource);
				}
				else
				{
					_faceImage.QueueLoadResource();
				}
			}
			else
			{
				// Set to default face
				_headMat.SetShaderParameter(_albedoTexParam, _defaultFace);
			}
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public MeshAsset? BodyMesh
	{
		get => _bodyMesh;
		set
		{
			ResourceAsset.Assign(ref _bodyMesh, value, this, OnBodyLoaded);
			OnBodyLoaded(null);
			if (_bodyMesh != null)
			{
				AddLoadCount();
				_bodyOverrided = true;
				if (_bodyMesh.IsResourceLoaded && _bodyMesh.Resource != null)
				{
					OnBodyLoaded(_bodyMesh.Resource);
				}
				else
				{
					_bodyMesh.QueueLoadResource();
				}
			}
			OnPropertyChanged();
		}
	}

	[ScriptProperty] public bool Ragdolling { get; private set; } = false;
	[ScriptProperty] public Vector3 RagdollPosition => VelocityPhysicalBone == null ? Vector3.Zero : VelocityPhysicalBone.GlobalPosition;
	[ScriptProperty] public Vector3 RagdollRotation => VelocityPhysicalBone == null ? Vector3.Zero : VelocityPhysicalBone.GlobalRotationDegrees.FlipEuler();

	// These two's not reliable yet, as it doesn't wait for mesh to load. TODO: Come back and fix
	public bool IsAvatarLoaded { get; private set; } = false;
	public event Action? AvatarLoaded;

	[ScriptProperty] public PTSignal RagdollStarted { get; private set; } = new();
	[ScriptProperty] public PTSignal RagdollStopped { get; private set; } = new();

	public override void InitOverrides()
	{
		HeadColor = TorsoColor = LeftArmColor = RightArmColor = LeftLegColor = RightLegColor = _defaultBodyColor;
		base.InitOverrides();
	}

	public override void Init()
	{
		FaceImage = null;

		Skeleton = GDNode.GetNode<Skeleton3D>(SkeletonPath);
		Skeleton.ShowRestOnly = false;
		HeadMeshInstance = GDNode.GetNode<MeshInstance3D>("Character/Poly/Skeleton3D/Head");
		TorsoMeshInstance = GDNode.GetNode<MeshInstance3D>("Character/Poly/Skeleton3D/Torso");
		LeftArmMeshInstance = GDNode.GetNode<MeshInstance3D>("Character/Poly/Skeleton3D/LeftArm");
		RightArmMeshInstance = GDNode.GetNode<MeshInstance3D>("Character/Poly/Skeleton3D/RightArm");
		LeftLegMeshInstance = GDNode.GetNode<MeshInstance3D>("Character/Poly/Skeleton3D/LeftLeg");
		RightLegMeshInstance = GDNode.GetNode<MeshInstance3D>("Character/Poly/Skeleton3D/RightLeg");
		Pivot = GDNode.GetNode<Node3D>("Character/Poly");

		Pivot.Scale = NodeSize;

		HeadMeshInstance.MaterialOverride = _headMat;
		TorsoMeshInstance.MaterialOverride = _torsoMat;
		LeftArmMeshInstance.MaterialOverride = _leftArmMat;
		RightArmMeshInstance.MaterialOverride = _rightArmMat;
		LeftLegMeshInstance.MaterialOverride = _leftLegMat;
		RightLegMeshInstance.MaterialOverride = _rightLegMat;

		AnimTree = GDNode.GetNode<AnimationTree>("AnimationTree");
		AnimTree.Active = true;
		RecvStateValue(CurrentState);
		RecvSpeedValue(CurrentSpeed);

		_advancesAnimTree = Root?.SessionType != World.SessionTypeEnum.Renderer;
		if (_advancesAnimTree)
		{
			AnimTree.CallbackModeProcess = AnimationMixer.AnimationCallbackModeProcess.Manual;
			if (!Globals.IsHeadless)
			{
				_screenNotifier = new() { Aabb = CharacterVisibility.ScreenBounds(NodeSize) };
				_screenNotifier.ScreenEntered += () => _isOnScreen = true;
				_screenNotifier.ScreenExited += () => _isOnScreen = false;
				GDNode.AddChild(_screenNotifier, @internal: Node.InternalMode.Back);
			}
		}

		base.Init();
		SetProcess(true);
	}

	public override void PreDelete()
	{
		// Free materials
		_headMat.Dispose();
		foreach (ShaderMaterial mat in LimbMats)
		{
			mat.Dispose();
		}

		foreach (Dynamic dyn in _attachmentEnumToDyn.Values)
		{
			dyn.DeletedAsChild = true;
			dyn.DeleteNow();
		}
		_attachmentEnumToDyn.Clear();

		base.PreDelete();
	}

	public override Node CreateGDNode()
	{
		return Globals.LoadNetworkedObjectScene(ClassName)!;
	}

	public override void EnterTree()
	{
		if (Parent is Physical phy)
		{
			_oldPhyParent = phy;

			// Configure default collision shape for PolytorianModel
			CollisionPivot = new()
			{
				Scale = NodeSize
			};
			CollisionShape = new()
			{
				Shape = _collisionBox
			};
			Physical.SetRemoteLinkOffset(CollisionShape, new(0, 3f - 0.1f, 0));
			Physical.SetRemoteLinkTarget(CollisionShape, CollisionPivot);
			GDNode.AddChild(CollisionPivot);
			CollisionPivot.Position = new(0, -3f, 0);

			phy.GDNode.AddChild(CollisionShape);
			phy.AddCollisionShape(CollisionShape);
			phy.UpdateCollision();
		}
		base.EnterTree();
	}

	public override void ExitTree()
	{
		if (_oldPhyParent != null)
		{
			_oldPhyParent.RemoveCollisionShape(CollisionShape!);
			if (Node.IsInstanceValid(CollisionPivot))
			{
				CollisionPivot.QueueFree();
			}

			CollisionPivot = null;
			CollisionShape = null;
		}
		base.ExitTree();
	}

	public override async void Ready()
	{
		if (Root == null)
		{
			// Create default character on null root (eg. loading screens/mobile)
			Animator = New<Animator>();
			Animator.Name = "Animator";
			Animator.Parent = this;
		}

		Animator = await WaitChild<Animator>("Animator", 5);

		if (Animator == null) return;

		Animator.SetNetworkAuthority(NetworkAuthority);

		Animator.AnimationTree = AnimTree;
		Animator.AnimatorInit();
		Animator.ImportAnimationRaw("emote_dance", "Dance");
		Animator.ImportAnimationRaw("emote_helicopter", "Helicopter");
		Animator.ImportAnimationRaw("emote_sit", "Sit");
		Animator.ImportAnimationRaw("emote_dance2", "Dance2");

		Animator.ImportOneShotAnimationRaw("emote_wave", "Wave");
		Animator.ImportOneShotAnimationRaw("emote_point", "Point");
		Animator.ImportOneShotAnimationRaw("emote_disagree", "Disagree");
		Animator.ImportOneShotAnimationRaw("emote_agree", "Agree");
		Animator.ImportOneShotAnimationRaw("emote_scream", "Scream");
		Animator.ImportOneShotAnimationRaw("emote_disappointed", "Disappointed");

		/*
		Animator.ImportOneShotAnimationRaw("poly_welcome", "polytorian_2/welcome");
		Animator.ImportOneShotAnimationRaw("avataredit_pose1", "polytorian_2/pose1");
		Animator.ImportOneShotAnimationRaw("avataredit_pose2", "polytorian_2/pose2");
		Animator.ImportOneShotAnimationRaw("avataredit_pose3", "polytorian_2/pose3");
		*/

		Animator.ImportOneShotAnimationRaw("slash", "ToolSlash", true);
		Animator.ImportOneShotAnimationRaw("eat", "ToolEat", true);
		Animator.ImportOneShotAnimationRaw("drink", "ToolDrink", true);
	}

	internal override void OnNodeSizeChanged(Vector3 newSize)
	{
		Pivot?.Scale = newSize;
		CollisionPivot?.Scale = newSize;
		_screenNotifier?.Aabb = CharacterVisibility.ScreenBounds(newSize);
		base.OnNodeSizeChanged(newSize);
	}

	public override void Process(double delta)
	{
		base.Process(delta);

		if (_updateClothDirty)
		{
			_updateClothDirty = false;
			UpdateClothMaterials();
		}

		_skippedAnimTime += delta;
		if (_screenNotifier != null && (IsHidden || !_isOnScreen)) return;

		_animRateCheckIn -= delta;
		if (_animRateCheckIn <= 0)
		{
			_animRateCheckIn = AnimRateCheckInterval;
			_animInterval = GetAnimInterval();
		}
		if (_skippedAnimTime < _animInterval) return;

		double animDelta = Math.Min(_skippedAnimTime, 5.0);
		_skippedAnimTime = 0;

		UpdateBlends((float)animDelta);
		if (_advancesAnimTree && AnimTree.Active)
		{
			AnimTree.Advance(animDelta);
		}
	}

	private void UpdateBlends(float delta)
	{
		for (int i = 0; i < _blendParams.Length; i++)
		{
			float current = _appliedBlends[i];
			float target = _blendTargets[i];
			if (current == target) continue;

			bool isLook = (CharacterModelBlendEnum)i is CharacterModelBlendEnum.LookX or CharacterModelBlendEnum.LookY;
			float newValue = isLook
				? Mathf.Lerp(current, target, MathUtils.ExpDecay(delta, LookBlendSpeed))
				: Mathf.MoveToward(current, target, delta * BlendSpeed);
			if (newValue == current) continue;

			_appliedBlends[i] = newValue;
			AnimTree.Set(_blendParams[i], newValue);
		}
	}

	/// <summary>
	/// Seconds between two pose updates, infinite while nothing can observe the pose
	/// </summary>
	private double GetAnimInterval()
	{
		if (!_advancesAnimTree || NeedsExactPose()) return 0;

		if (Globals.IsHeadless)
		{
			return IsHidden ? double.PositiveInfinity : ServerAnimInterval;
		}

		if (Parent is Player { IsLocal: true } || Animator is { IsPlayingOneShot: true }) return 0;
		if (Root?.Environment.CurrentCamera?.Target is Dynamic target && (target == this || target == Parent)) return 0;

		Camera3D? camera = GDNode.GetViewport()?.GetCamera3D();
		if (camera == null || camera.Projection != Camera3D.ProjectionType.Perspective) return 0;

		return CharacterVisibility.UpdateInterval(NodeSize, camera.GlobalPosition.DistanceTo(GetGlobalPosition()), camera.Fov);
	}

	/// <summary>
	/// Whether a script, a ragdoll, a tool or a collider depends on the pose of every frame
	/// </summary>
	private bool NeedsExactPose()
	{
		if (_attachmentRequested || Ragdolling) return true;

		if (Parent is NPC npc)
		{
			foreach (Instance child in npc.Children)
			{
				if (child is Tool) return true;
			}
		}

		foreach (Instance child in Children)
		{
			if (child is Accessory && HasContacts(child)) return true;
		}
		return false;
	}

	/// <summary>
	/// Whether a part below root collides or has its touch events listened to
	/// </summary>
	private static bool HasContacts(Instance root)
	{
		foreach (Instance child in root.Children)
		{
			if (child is Physical { CanCollide: true } or Physical { PhysicalArea.Monitoring: true } || HasContacts(child)) return true;
		}
		return false;
	}

	private void UpdateClothMaterials()
	{
		// TODO: combine the face into the composite texture
		// currently the head gets a unique material since its face isn't baked into the texture

		List<Texture2D> layers = [];
		foreach (Clothing clothing in GetChildrenOfClass<Clothing>())
		{
			// Skip unloaded ones
			if (clothing.ClothTexture != null)
			{
				layers.Add(clothing.ClothTexture);
			}
		}

		// The shader draws from back to front, like a painter
		// clothing is ordered from front to back
		layers.Reverse();
		if (layers.Count > _clothLayerParams.Length)
		{
			layers = [CombineClothLayers(layers)];
		}

		foreach (ShaderMaterial mat in LimbMats)
		{
			for (int i = 0; i < _clothLayerParams.Length; i++)
			{
				mat.SetShaderParameter(_clothLayerParams[i], i < layers.Count ? layers[i] : null!);
			}
		}
	}

	private static ImageTexture CombineClothLayers(List<Texture2D> layers)
	{
		Image result = Image.CreateEmpty(ClothingWidth, ClothingHeight, false, ClothingFormat);
		foreach (Texture2D texture in layers)
		{
			Image image = texture.GetImage();
			// just in case the clothing isn't the correct format or size
			// Godot will skip these if the format or size already match
			image.Convert(ClothingFormat);
			image.Resize(ClothingWidth, ClothingHeight);
			result.BlendRect(image, _clothingRect, Vector2I.Zero);
		}
		return ImageTexture.CreateFromImage(result);
	}

	private void OnFaceLoaded(Resource tex)
	{
		_headMat.SetShaderParameter(_albedoTexParam, (Texture2D)tex);
		if (!_faceLoaded)
		{
			_faceLoaded = true;
			AssetLoadCheckout();
		}
	}

	private void AddLoadCount()
	{
		IsAvatarLoaded = false;
		_toBeLoadedCount++;
	}

	private void AssetLoadCheckout()
	{
		_toBeLoadedCount--;
		if (_toBeLoadedCount < 0)
		{
			_toBeLoadedCount = 0;
		}
		if (!IsAvatarLoaded && _toBeLoadedCount == 0)
		{
			IsAvatarLoaded = true;
			AvatarLoaded?.Invoke();
		}
	}

	private void OnBodyLoaded(Resource? resource)
	{
		if (resource is PackedScene scene)
		{
			if (_bodyPkScene == scene) return;
			_bodyPkScene = scene;

			Node n = scene.Instantiate();

			ApplyBodyPart(n, HeadMeshInstance, "Head");
			ApplyBodyPart(n, LeftArmMeshInstance, "LeftArm");
			ApplyBodyPart(n, RightArmMeshInstance, "RightArm");
			ApplyBodyPart(n, LeftLegMeshInstance, "LeftLeg");
			ApplyBodyPart(n, RightLegMeshInstance, "RightLeg");
			ApplyBodyPart(n, TorsoMeshInstance, "Torso");

			n.QueueFree();
		}
		else if (resource == null)
		{
			_bodyPkScene = null;
			ApplyDefaultBodyPart(HeadMeshInstance, "Head");
			ApplyDefaultBodyPart(LeftArmMeshInstance, "LeftArm");
			ApplyDefaultBodyPart(RightArmMeshInstance, "RightArm");
			ApplyDefaultBodyPart(LeftLegMeshInstance, "LeftLeg");
			ApplyDefaultBodyPart(RightLegMeshInstance, "RightLeg");
			ApplyDefaultBodyPart(TorsoMeshInstance, "Torso");
		}
	}

	private static void ApplyDefaultBodyPart(MeshInstance3D m3d, string k)
	{
		m3d.Mesh = GD.Load<Godot.Mesh>($"res://assets/models/bodyparts/default/{k}.tres");
	}

	private static void ApplyBodyPart(Node source, MeshInstance3D target, string sourceName)
	{
		if (source.GetNodeOrNull($"Poly/Skeleton3D/{sourceName}") is MeshInstance3D m3d)
		{
			target.Mesh = m3d.Mesh;
		}
		else
		{
			throw new Exception("Invalid Body Mesh");
		}
	}

	[ScriptMethod]
	public void StartRagdoll(Vector3? force = null)
	{
		force ??= Vector3.Zero;
		if (Root?.Network != null && !HasAuthority)
		{
			NetStartRagdoll(force.Value);
			return;
		}
		Rpc(nameof(NetStartRagdoll), force.Value);
	}

	[ScriptMethod]
	public void StopRagdoll()
	{
		if (Root?.Network != null && !HasAuthority)
		{
			NetStopRagdoll();
			return;
		}
		Rpc(nameof(NetStopRagdoll));
	}

	[NetRpc(AuthorityMode.Authority, CallLocal = true, TransferMode = TransferMode.Reliable)]
	private async void NetStartRagdoll(Vector3 force)
	{
		if (_lastPhysicalBoneSim != null) return;

		// Nodes that are added during the ragdoll would show the standing pose until the next frame
		foreach (AttachmentPoint point in _attachmentPoints.Values)
		{
			GetOrCreateBoneNode(point.Bone);
		}

		// need a new one each time cuz godot won't adapt dynamically to bones
		PhysicalBoneSimulator3D s = Globals.CreateInstanceFromScene<PhysicalBoneSimulator3D>(RagdollScene);

		VelocityPhysicalBone = s.GetNode<PhysicalBone3D>("Physical Bone UpperTorso");

		Skeleton.AddChild(s);

		s.Active = true;
		s.PhysicalBonesStartSimulation();

		_lastPhysicalBoneSim = s;

		VelocityPhysicalBone.LinearVelocity = force / VelocityPhysicalBone.GravityScale;
		Ragdolling = true;
		RagdollStarted.Invoke();
	}

	[NetRpc(AuthorityMode.Authority, CallLocal = true, TransferMode = TransferMode.Reliable)]
	private void NetStopRagdoll()
	{
		if (_lastPhysicalBoneSim == null) return;

		_lastPhysicalBoneSim.PhysicalBonesStopSimulation();
		_lastPhysicalBoneSim.Active = false;
		_lastPhysicalBoneSim.QueueFree();
		_lastPhysicalBoneSim = null;
		VelocityPhysicalBone = null;

		Ragdolling = false;
		RagdollStopped.Invoke();
	}

	[ScriptMethod]
	public override Dynamic GetAttachment(CharacterAttachmentEnum attachmentEnum)
	{
		if (!_attachmentRequested)
		{
			_attachmentRequested = true;
			_animRateCheckIn = 0;
		}
		return GetOrCreateAttachment(attachmentEnum);
	}

	internal override Dynamic GetOrCreateAttachment(CharacterAttachmentEnum attachmentEnum)
	{
		if (!_attachmentEnumToDyn.TryGetValue(attachmentEnum, out Dynamic? dyn) || dyn.IsDeleted || !Node.IsInstanceValid(dyn.GDNode))
		{
			Node3D a = CreateAttachmentNode(attachmentEnum);
			dyn = New<Dynamic>();
			dyn.OverrideGDNode(a);
			_attachmentEnumToDyn[attachmentEnum] = dyn;
		}

		return dyn;
	}

	private Node3D CreateAttachmentNode(CharacterAttachmentEnum attachmentEnum)
	{
		if (!_attachmentPoints.TryGetValue(attachmentEnum, out AttachmentPoint point))
		{
			throw new NotImplementedException();
		}

		Node3D attachment = new() { Name = point.Name, Transform = point.Offset };
		GetOrCreateBoneNode(point.Bone).AddChild(attachment);
		return attachment;
	}

	private BoneAttachment3D GetOrCreateBoneNode(string bone)
	{
		// Can be requested before Init, when Skeleton is not set yet
		Skeleton3D skeleton = GDNode.GetNode<Skeleton3D>(SkeletonPath);
		string nodeName = "O_" + bone.Replace('.', '_');
		BoneAttachment3D? boneNode = skeleton.GetNodeOrNull<BoneAttachment3D>(nodeName);
		if (boneNode == null)
		{
			boneNode = new() { Name = nodeName, BoneName = bone };
			skeleton.AddChild(boneNode);
		}
		return boneNode;
	}

	public override void RecvBlendValue(CharacterModelBlendEnum blendName, float blendValue)
	{
		if (!float.IsFinite(blendValue)) return;
		_blendTargets[(int)blendName] = blendValue;
	}

	public override void RecvSpeedValue(float speedValue)
	{
		if (!float.IsFinite(speedValue) || speedValue == _appliedSpeed) return;
		if (!Node.IsInstanceValid(AnimTree)) return;

		_appliedSpeed = speedValue;
		AnimTree.Set(_timeScaleParam, speedValue);
	}

	public override void RecvStateValue(CharacterModelStateEnum state)
	{
		if (!Node.IsInstanceValid(AnimTree)) return;

		bool walking = state == CharacterModelStateEnum.Walking;
		bool running = state == CharacterModelStateEnum.Running;
		bool climbing = state == CharacterModelStateEnum.Climbing;

		AnimTree.Set(_idleCondition, state == CharacterModelStateEnum.Idle);
		AnimTree.Set(_movingCondition, walking || running);
		AnimTree.Set(_notMovingCondition, !walking && !running);
		AnimTree.Set(_jumpingCondition, state == CharacterModelStateEnum.Jumping);
		AnimTree.Set(_climbingCondition, climbing);
		AnimTree.Set(_notClimbingCondition, !climbing);
		AnimTree.Set(_walkingCondition, walking);
		AnimTree.Set(_runningCondition, running);
	}

	public override void ApplyCameraModifier(Camera camera)
	{
		Camera3D cam3D = camera.Camera3D;
		Transform3D camTransform = cam3D.GlobalTransform;
		Transform3D charTransform = GetGlobalTransform();

		Vector3 camForward = -camTransform.Basis.Z.Normalized();

		Vector3 localForward = charTransform.Basis.Inverse() * camForward;
		localForward = localForward.Normalized();

		float lookY = Mathf.Clamp(localForward.Y, -1f, 1f);
		float lookX = -localForward.X;

		NetRecvLookBlend(lookY, lookX);

		double now = Time.GetTicksMsec() / 1000.0;
		bool changed = !Mathf.IsEqualApprox(lookX, _lastLookBlendX, 0.005f) || !Mathf.IsEqualApprox(lookY, _lastLookBlendY, 0.005f);

		if ((changed && now >= _lastNetUpdateTime + NetLookBlendUpdateInterval) || now >= _lastNetUpdateTime + 1)
		{
			_lastNetUpdateTime = now;
			_lastLookBlendX = lookX;
			_lastLookBlendY = lookY;
			Rpc(nameof(NetRecvLookBlend), lookY, lookX);
		}
	}

	[NetRpc(AuthorityMode.Authority, TransferMode = TransferMode.UnreliableOrdered)]
	private void NetRecvLookBlend(float lookYBlend, float lookXBlend)
	{
		RecvBlendValue(CharacterModelBlendEnum.LookX, lookXBlend);
		RecvBlendValue(CharacterModelBlendEnum.LookY, lookYBlend);
	}

	[ScriptMethod]
	public void LoadAppearance(int userID, bool loadTool = true)
	{
		ClearAppearance();
		_ = InternalLoadAppearance(userID, loadTool);
	}

	[ScriptMethod]
	public void ClearAppearance()
	{
		// Cancel an appearance that is still loading, it would undo the clear
		_loadAppearanceCount++;

		HeadColor = _defaultBodyColor;
		TorsoColor = _defaultBodyColor;
		LeftArmColor = _defaultBodyColor;
		RightArmColor = _defaultBodyColor;
		LeftLegColor = _defaultBodyColor;
		RightLegColor = _defaultBodyColor;
		FaceImage = null;
		_faceOverrided = false;
		_bodyOverrided = false;

		foreach (Instance item in GetChildren())
		{
			if (item is Accessory or Clothing)
			{
				item.Delete();
			}
		}
	}

	private static void MatSetAlbedo(ShaderMaterial mat, Color albedo)
	{
		mat.Shader = (albedo.A == 1) ? _limbShader : _transparentLimbShader;
		mat.SetShaderParameter(_albedoParam, albedo);
	}

	private static Color MatGetAlbedo(ShaderMaterial mat) => (Color)mat.GetShaderParameter(_albedoParam);

	internal async Task<AvatarLoadResponse> InternalLoadAppearance(int userID, bool loadTool = false, bool loadToolNpc = false)
	{
		_loadAppearanceCount++;

		// Prevent reloading
		int myCount = _loadAppearanceCount;

		APIAvatarResponse avatarData = await PolyAPI.GetUserAvatarFromID(userID);
		if (myCount != _loadAppearanceCount) throw new OperationCanceledException("The avatar is cancelled");

		if (IsDeleted)
		{
			throw new OperationCanceledException("The avatar is deleted");
		}

		// Apply body color
		HeadColor = Color.FromString(avatarData.Colors.Head, _defaultBodyColor);
		TorsoColor = Color.FromString(avatarData.Colors.Torso, _defaultBodyColor);
		LeftArmColor = Color.FromString(avatarData.Colors.LeftArm, _defaultBodyColor);
		RightArmColor = Color.FromString(avatarData.Colors.RightArm, _defaultBodyColor);
		LeftLegColor = Color.FromString(avatarData.Colors.LeftLeg, _defaultBodyColor);
		RightLegColor = Color.FromString(avatarData.Colors.RightLeg, _defaultBodyColor);

		bool hasTool = false;

		foreach (APIAvatarAsset asset in avatarData.Assets)
		{
			if (asset.Type == "clothing")
			{
				PTImageAsset txt = New<PTImageAsset>();
				txt.ImageID = (uint)asset.ID;
				Clothing c = New<Clothing>();
				c.Name = asset.Name;
				c.Image = txt;
				c.Parent = this;
			}
			else if (asset.Type == "face")
			{
				if (_faceOverrided) continue;
				PTImageAsset face = New<PTImageAsset>();
				face.ImageID = (uint)asset.ID;
				FaceImage = face;
			}
			else if (asset.Type == "body")
			{
				if (_bodyOverrided) continue;
				var body = New<PTMeshAsset>();
				body.AssetID = (uint)asset.ID;
				BodyMesh = body;
			}
			else if (asset.Type == "hat" || asset.Type == "tool")
			{
				try
				{
					if (asset.Type == "hat")
					{
						Root.Insert.CreateAccessory(asset.ID, asset.Name, asset.AccessoryType).Parent = this;
					}
					else if (Parent is Player plr && loadTool)
					{
						hasTool = true;
						if (plr.Inventory.FindChild(asset.Name) == null && plr.HoldingTool?.Name != asset.Name)
						{
							Root.Insert.CreateTool(asset.ID, asset.Name).Parent = plr.Inventory;
						}
					}
					else if (Parent is NPC npc && loadToolNpc)
					{
						hasTool = true;
						npc.EquipTool(Root.Insert.CreateTool(asset.ID, asset.Name));
					}
				}
				catch (Exception ex)
				{
					PT.PrintErr(ex);
				}
			}
		}

		AssetLoadCheckout();

		return new() { HasTool = hasTool };
	}

	internal async Task WaitForAppearanceLoad()
	{
		if (FaceImage != null && !FaceImage.IsResourceLoaded)
		{
			await FaceImage.ResourceLoadedInternal.Wait();
		}
		if (BodyMesh != null && !BodyMesh.IsResourceLoaded)
		{
			await BodyMesh.ResourceLoadedInternal.Wait();
		}

		Instance checkOn = this;

		// Check on NPC for loading tools
		if (Parent is NPC)
		{
			checkOn = Parent;
		}

		foreach (var item in checkOn.GetDescendants())
		{
			if (item is Mesh m)
			{
				if (m.Loading)
				{
					await m.Loaded.Wait();
				}
			}
			else if (item is Clothing c)
			{
				if (c.Image != null && !c.Image.IsResourceLoaded)
				{
					await c.Image.ResourceLoadedInternal.Wait();
				}
			}
		}
	}

	internal void QueueRenderCloth()
	{
		// Without a display nothing shows the clothes
		_updateClothDirty = !Globals.IsHeadless;
	}

	public void SetAnimationOverrideTo(bool to)
	{
		AnimTree.Active = !to;
	}

	internal struct AvatarLoadResponse()
	{
		public bool HasTool = false;
	}
}
