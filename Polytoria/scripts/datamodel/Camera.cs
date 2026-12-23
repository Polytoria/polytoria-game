// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Godot.Collections;
using Polytoria.Attributes;
using Polytoria.Client.Settings;
using Polytoria.Scripting;
using Polytoria.Shared.Misc;
using Polytoria.Utils;
using System;
using static Polytoria.Datamodel.Environment;

namespace Polytoria.Datamodel;

[Instantiable]
public sealed partial class Camera : Dynamic
{
	public const float ClipSafeMargin = 2.0f;
	public const float DefaultZoomDistance = 10.0f;
	public const float DefaultScrollSensitivity = 15.0f;
	private const float TrackpadPinchZoomSensitivity = 0.75f;
	private const float TrackpadPanSensitivity = 10.0f;
	private static readonly float PitchMax = Mathf.DegToRad(89f);

	// override default +Z forward orientation as that would be incorrect for the camera
	[ScriptProperty] new public Vector3 Forward => -GetGlobalTransform().Basis.Z.Normalized();

	private CameraModeEnum _mode;
	private PhysicsRayQueryParameters3D? _clipQuery;
	private float _fov;
	private bool _clipThroughWalls;
	private float _minDistance;
	private float _maxDistance;
	private float _scrollSensitivity;
	private bool _orthographic;
	private float _lerpSpeed;
	private float _scrollLerpSpeed;
	private float _orthographicSize;
	private Vector3 _positionOffset;
	private Quaternion _rotationOffset = Quaternion.Identity;
	private bool _isFirstPerson;
	private float _sensitivityMultipler = 1f;
	private bool _canLock = true;
	private float _xSpeed = 120.0f;
	private float _ySpeed = 120.0f;
	private bool _followLerp = false;
	private bool _dragPanning = false;
	private bool _ctrlLocked = false;
	private bool _alwaysLocked = false;

	private float _near;
	private float _far;

	private float _moveSpeed = 8f;
	private Dynamic? _target = null;

	private bool _isMouseCaptured;
	private Vector2I _lastMousePosition;

	private Quaternion _lastRotationOffset = Quaternion.Identity;
	private float _deltaPitch = 0f;
	// flip camera around immediately
	private float _deltaYaw = Mathf.Pi;

	private float _targetZoom = DefaultZoomDistance;
	private float _currentZoom = DefaultZoomDistance;
	private float _distance = DefaultZoomDistance;
	private bool _turning = false;
	private Vector2 _turnStartPos;
	private InputHelper _inputHelper = null!;

	internal Camera3D Camera3D = null!;
	internal bool IsTurning => _turning;

	[Editable, ScriptProperty, DefaultValue(CameraModeEnum.Follow)]
	public CameraModeEnum Mode
	{
		get => _mode;
		set
		{
			// Matching EnterFirstPerson is ran in CameraProcess
			if (IsFirstPerson && value != CameraModeEnum.Follow)
				ExitFirstPerson();

			if (_mode == CameraModeEnum.Follow && value != CameraModeEnum.Follow)
			{
				_dragPanning = false;
				if (_turning)
				{
					StopTurning();
				}
			}

			_mode = value;

			if (value == CameraModeEnum.Follow && !_turning && (CtrlLocked || AlwaysLocked) && Root.Environment?.CurrentCamera == this && Root.Input?.IsGameFocused == true)
			{
				StartTurning();
			}

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue(75)]
	public float FOV
	{
		get => _fov;
		set
		{
			_fov = value;
			Camera3D.Fov = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue(false)]
	public bool ClipThroughWalls
	{
		get => _clipThroughWalls;
		set
		{
			_clipThroughWalls = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue(0f)]
	public float MinDistance
	{
		get => _minDistance;
		set
		{
			_minDistance = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue(20f)]
	public float MaxDistance
	{
		get => _maxDistance;
		set
		{
			_maxDistance = value;
			OnPropertyChanged();
		}
	}

	[ScriptProperty]
	public float Distance
	{
		get => _distance;
		set
		{
			_targetZoom = value;
			LimitZoomDistance();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue(DefaultScrollSensitivity)]
	public float ScrollSensitivity
	{
		get => _scrollSensitivity;
		set
		{
			_scrollSensitivity = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue(false)]
	public bool Orthographic
	{
		get => _orthographic;
		set
		{
			_orthographic = value;
			Camera3D.Projection = value ? Camera3D.ProjectionType.Orthogonal : Camera3D.ProjectionType.Perspective;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue(false)]
	public bool FollowLerp
	{
		get => _followLerp;
		set { _followLerp = value; OnPropertyChanged(); }
	}

	[Editable, ScriptProperty, DefaultValue(15f)]
	public float LerpSpeed
	{
		get => _lerpSpeed;
		set
		{
			_lerpSpeed = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue(1f)]
	public float OrthographicSize
	{
		get => _orthographicSize;
		set
		{
			_orthographicSize = value;
			Camera3D.Size = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue(0.05f)]
	public float Near
	{
		get => _near;
		set
		{
			_near = Camera3D.Near = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue(4000f)]
	public float Far
	{
		get => _far;
		set
		{
			_far = Camera3D.Far = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public Vector3 PositionOffset
	{
		get => _positionOffset;
		set
		{
			_positionOffset = value;
			OnPropertyChanged();
		}
	}

	[ScriptProperty, CloneIgnore, SaveIgnore]
	public Quaternion QuaternionOffset
	{
		get => _rotationOffset;
		set
		{
			_rotationOffset = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public Vector3 RotationOffset
	{
		get => QuaternionOffset.GetEuler().RadToDeg();
		set
		{
			QuaternionOffset = Quaternion.FromEuler(value.DegToRad());
			OnPropertyChanged();
		}
	}

	[ScriptProperty]
	public bool IsFirstPerson
	{
		get => _isFirstPerson;
		private set
		{
			_isFirstPerson = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public bool CanLock
	{
		get => _canLock;
		set
		{
			_canLock = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public float SensitivityMultiplier
	{
		get => _sensitivityMultipler;
		set
		{
			_sensitivityMultipler = value;
			OnPropertyChanged();
		}
	}

	// TODO: shared sensitivity?
	[ScriptProperty]
	public float Sensitivity => Root.SessionType == World.SessionTypeEnum.Creator ? 1 : ClientSettingsService.Instance.Get<float>(ClientSettingKeys.General.CameraSensitivity) * _sensitivityMultipler;

	[ScriptProperty]
	public float HorizontalSpeed
	{
		get => _xSpeed; set => _xSpeed = value;
	}

	[ScriptProperty]
	public float VerticalSpeed
	{
		get => _ySpeed; set => _ySpeed = value;
	}

	[Editable, ScriptProperty, DefaultValue(15f)]
	public float ScrollLerpSpeed
	{
		get => _scrollLerpSpeed;
		set { _scrollLerpSpeed = value; OnPropertyChanged(); }
	}

	[ScriptProperty]
	public bool CtrlLocked
	{
		get => _ctrlLocked;
		set
		{
			_ctrlLocked = value;
			if (_ctrlLocked)
			{
				if (!_dragPanning)
				{
					StartTurning();
				}
			}
			else
			{
				if (!AlwaysLocked && !_dragPanning)
				{
					StopTurning();
				}
			}
			OnPropertyChanged();
		}
	}

	[ScriptProperty]
	public bool AlwaysLocked
	{
		get => _alwaysLocked;
		set
		{
			_alwaysLocked = value;
			if (_alwaysLocked)
			{
				CtrlLocked = true;
			}
			OnPropertyChanged();
		}
	}

	[ScriptProperty]
	public Dynamic? Target
	{
		get
		{
			if (_target != null && _target.IsDeleted)
			{
				_target = null;
			}
			return _target;
		}
		set => _target = value;
	}

	[ScriptEnum]
	public enum CameraModeEnum
	{
		Follow = 0,
		Free = 1,
		Scripted = 2,
	}

	public enum LegacyCameraModeEnum
	{
		FollowPlayer = 0,
		Free = 1,
		Scripted = 2,
	}

	[ScriptProperty]
	public PTSignal FirstPersonEntered { get; private set; } = new();

	[ScriptProperty]
	public PTSignal FirstPersonExited { get; private set; } = new();

	/// <summary>
	/// Should camera be updating itself or not.
	/// </summary>
	internal bool UpdateCameraSelf = true;

	public override void EnterTree()
	{
		// keep the current camera current
		EnforceCurrentCam();

		base.EnterTree();
	}

	public override void ExitTree()
	{
		// keep the current camera current
		EnforceCurrentCam();

		base.ExitTree();
	}

	private void EnforceCurrentCam()
	{
		// idk godot
		Callable.From(() =>
		{
			Root.Environment?.EnforceCamera();
		}).CallDeferred();
	}


	public override void Init()
	{
		base.Init();

		GDNode.AddChild(_inputHelper = new(), @internal: Node.InternalMode.Back);
		_inputHelper.GodotUnhandledInputEvent += OnInput;
		_inputHelper.GodotInputEvent += OnInputEarly;

		GDNode3D.AddChild(Camera3D = new());

		FOV = 75;

		if (Root.Input != null)
		{
			Root.Input.GameFocused.Connect(OnGameFocused);
			Root.Input.GameUnfocused.Connect(OnGameUnfocused);
		}

		SetProcess(true);
	}

	public override void PreDelete()
	{
		_inputHelper.GodotUnhandledInputEvent -= OnInput;
		_inputHelper.GodotInputEvent -= OnInputEarly;
		_inputHelper.QueueFree();
		if (Root.Input != null)
		{
			Root.Input.GameFocused.Disconnect(OnGameFocused);
			Root.Input.GameUnfocused.Disconnect(OnGameUnfocused);
		}
		base.PreDelete();
	}

	public override void Process(double delta)
	{
		if (UpdateCameraSelf)
		{
			CameraProcess(delta);
		}
		base.Process(delta);
	}

	internal void CameraProcess(double delta)
	{
		if (Root.Environment.CurrentCamera != this) return;
		if (Mode == CameraModeEnum.Follow && Target != null)
		{
			if (Root.Input.IsGameFocused)
			{
				if (Input.IsActionPressed(InputActions.ZoomIn))
				{
					_targetZoom -= ScrollSensitivity / 0.4f * (float)delta;
				}
				if (Input.IsActionPressed(InputActions.ZoomOut))
				{
					_targetZoom += ScrollSensitivity / 0.4f * (float)delta;
				}

				// Handle Controller Right stick input
				Vector2 axis = Input.GetVector(InputActions.CameraRightward, InputActions.CameraLeftward, InputActions.CameraDownward, InputActions.CameraUpward);

				RotateCamera(axis, 2 * (float)delta, 3 * (float)delta);
			}

			Vector3 computedPosition = Target.Position + PositionOffset;
			Quaternion currentQuaternion = UpdateRotation();

			LimitZoomDistance();

			if ((IsFirstPerson || AlwaysLocked) && Root.Input.IsGameFocused)
			{
				if (Root.Input.CursorLocked)
				{
					Root.Input.CursorVisible = false;
					Input.MouseMode = Input.MouseModeEnum.Captured;
					Root.Input.OverrideMousePosTo = GDNode.GetViewport().GetVisibleRect().GetCenter();
					Root.Input.OverrideMousePos = true;
					_turning = true;
				}
				else
				{
					_turning = false;
					Root.Input.OverrideMousePos = false;
				}
			}

			if (_targetZoom <= 0)
			{
				if (!IsFirstPerson)
				{
					EnterFirstPerson();
				}
			}
			else
			{
				if (IsFirstPerson)
				{
					ExitFirstPerson();
				}
			}

			_currentZoom = Mathf.Lerp(_currentZoom, _targetZoom, MathUtils.ExpDecay((float)delta, ScrollLerpSpeed));
			float finalizedZoom = _currentZoom;

			if (!ClipThroughWalls)
			{
				Vector3 desiredCamPos = computedPosition + (currentQuaternion * new Vector3(0, 0, _currentZoom));
				Vector3 origin = computedPosition;

				PhysicsDirectSpaceState3D spaceState = Camera3D.GetWorld3D().DirectSpaceState;
				_clipQuery ??= new PhysicsRayQueryParameters3D();
				_clipQuery.From = origin;
				_clipQuery.To = desiredCamPos;
				_clipQuery.HitFromInside = false;

				// Fliter only clipping layers
				_clipQuery.CollisionMask = Entity.CameraClipCollisionLayerMask;

				using Dictionary result = spaceState.IntersectRay(_clipQuery);

				if (result.Count > 0)
				{
					Vector3 hitPoint = (Vector3)result["position"];

					float hitDist = origin.DistanceTo(hitPoint) - ClipSafeMargin;
					finalizedZoom = Mathf.Max(0, hitDist);
				}
			}

			_distance = finalizedZoom;

			Vector3 posSetto = computedPosition + (currentQuaternion * new Vector3(0, 0, _distance));

			// Apply position/rotation
			if (FollowLerp)
			{
				GDNode3D.GlobalPosition = GDNode3D.GlobalPosition.Lerp(posSetto, MathUtils.ExpDecay((float)delta, LerpSpeed));
			}
			else
			{
				GDNode3D.GlobalPosition = posSetto;
			}
		}
		else if (Mode == CameraModeEnum.Free)
		{
			Quaternion currentQuaternion = UpdateRotation();

			if (Input.IsKeyPressed(Key.Ctrl)) return;
			if (!Root.Input.IsGameFocused) return;
			Vector2 horizontalInput = Input.GetVector(InputActions.Leftward, InputActions.Rightward, InputActions.Forward, InputActions.Backward);
			float verticalInput = Input.GetAxis(InputActions.Downward, InputActions.Upward);

			Vector3 movement = new(horizontalInput.X, verticalInput, horizontalInput.Y);

			if (movement == Vector3.Zero) return;

			float speedMultiplier = Input.IsActionPressed(InputActions.FreelookShift) ? 1.75f : 1;

			GDNode3D.GlobalPosition += currentQuaternion * (movement * (_moveSpeed * speedMultiplier) * (float)delta);
		}
	}

	private Quaternion UpdateRotation()
	{
		// have to use the rotation offset from the last update, otherwise the camera won't rotate
		// according to (potential) new changes
		Vector3 tempRotation = (_lastRotationOffset.Inverse() * Quaternion).GetEuler();
		float targetPitch = tempRotation.X + _deltaPitch;
		float targetYaw = tempRotation.Y + _deltaYaw;

		_deltaPitch = _deltaYaw = 0;
		_lastRotationOffset = QuaternionOffset;

		// finite checks are required here since NaN will survive through Mathf.Clamp and Mathf.Wrap,
		// and passing +∞ or -∞ to Mathf.Wrap will result in NaN
		Quaternion quaternion = QuaternionOffset * Quaternion.FromEuler(new(
			Mathf.IsFinite(targetPitch) ? Mathf.Clamp(targetPitch, -PitchMax, PitchMax) : 0f,
			Mathf.IsFinite(targetYaw) ? Mathf.Wrap(targetYaw, -Mathf.Pi, Mathf.Pi) : Mathf.Pi,
			0
		));
		GDNode3D.GlobalBasis = new(quaternion);
		return quaternion;
	}

	private void LimitZoomDistance()
	{
		// Limit zoom distance
		if (_targetZoom < MinDistance)
		{
			_targetZoom = MinDistance;
		}
		if (_targetZoom > MaxDistance)
		{
			_targetZoom = MaxDistance;
		}
	}
	private void EnterFirstPerson()
	{
		if (Mode != CameraModeEnum.Follow) return;
		IsFirstPerson = true;
		_targetZoom = 0;
		if (!CtrlLocked && !_dragPanning)
		{
			Root.Input.CursorVisible = false;
			Root.Input.CursorLocked = true;
			StartTurning();
		}
		FirstPersonEntered?.Invoke();
	}

	private void ExitFirstPerson(bool resetZoom = false)
	{
		if (Mode != CameraModeEnum.Follow) return;
		IsFirstPerson = false;
		if (resetZoom)
		{
			_targetZoom = DefaultZoomDistance;
		}
		if (!CtrlLocked && !_dragPanning)
		{
			Root.Input.CursorVisible = true;
			Root.Input.CursorLocked = false;
			StopTurning();
		}
		FirstPersonExited?.Invoke();
	}

	private void OnGameFocused()
	{
		if (AlwaysLocked)
		{
			CtrlLocked = true;
		}

		if (IsFirstPerson || AlwaysLocked || CtrlLocked || _dragPanning)
		{
			StartTurning();
		}
	}

	private void OnGameUnfocused()
	{
		if (_turning)
		{
			StopTurning();
		}
	}

	private void ToggleFirstPerson()
	{
		if (IsFirstPerson)
		{
			ExitFirstPerson(true);
		}
		else
		{
			EnterFirstPerson();
		}
	}

	private void StartTurning()
	{
		if (Mode != CameraModeEnum.Follow) return;
		_turning = true;

		_turnStartPos = GDNode.GetViewport().GetMousePosition();

		if (!Root.Input.CursorLocked)
		{
			Root.Input.CursorLocked = true;
			Root.Input.OverrideMousePos = false;
			return;
		}

		Vector2 screenCenter = GDNode.GetViewport().GetVisibleRect().GetCenter();
		GDNode.GetViewport().WarpMouse(screenCenter);

		Root.Input.OverrideMousePosTo = Root.Input.MousePosition;
		Root.Input.OverrideMousePos = true;
		Input.MouseMode = Input.MouseModeEnum.Captured;
	}

	private void StopTurning()
	{
		if (Mode != CameraModeEnum.Follow) return;
		_turning = false;
		if (!Root.Input.CursorLocked)
		{
			Root.Input.CursorVisible = true;
			Root.Input.OverrideMousePos = false;
		}
		else
		{
			Root.Input.CursorVisible = true;
			Root.Input.CursorLocked = false;
			Root.Input.OverrideMousePos = false;
		}
		GDNode.GetViewport().WarpMouse(_turnStartPos);
#if GODOT_WINDOWS
		GDNode.GetViewport().WarpMouse(_turnStartPos); // Workaround for godotengine/godot#119205
#endif
	}

	private void OnInput(InputEvent @event)
	{
		if (Root.Environment.CurrentCamera != this) return;

		if (!Root.Input.IsGameFocused) return;
		if (@event is InputEventMouseButton btnEvent2)
		{
			if (btnEvent2.Pressed)
			{
				// Handle scroll events
				switch (btnEvent2.ButtonIndex)
				{
					case MouseButton.WheelUp:
						_targetZoom -= ScrollSensitivity / 5;
						break;

					case MouseButton.WheelDown:
						_targetZoom += ScrollSensitivity / 5;
						break;
				}
			}
		}
		else if (@event is InputEventMagnifyGesture magnifyGesture)
		{
			ZoomByMagnifyGesture(magnifyGesture);
		}
		else if (@event is InputEventPanGesture panGesture)
		{
			RotateByPanGesture(panGesture);
		}

		if (Mode == CameraModeEnum.Scripted) return;

		if (Mode == CameraModeEnum.Free)
		{
			HandleFreeCam(@event);
			return;
		}

		if (@event is InputEventMouseButton btnEvent)
		{
			if (btnEvent.ButtonIndex == MouseButton.Right)
			{
				if (IsFirstPerson || CtrlLocked || AlwaysLocked)
				{
					if (!btnEvent.Pressed)
					{
						_dragPanning = false;
					}
					if (AlwaysLocked) return;
				}
				else if (btnEvent.Pressed)
				{
					if (!Root.Input.CursorLocked)
					{
						_dragPanning = true;
						StartTurning();
						Root.Input.CursorLocked = true;
						Root.Input.CursorVisible = false;
					}
				}
				else
				{
					_dragPanning = false;
					if (_turning)
					{
						StopTurning();
						Root.Input.CursorLocked = false;
						Root.Input.CursorVisible = true;
					}
				}
			}
		}

		// Toggle first person
		if (@event.IsActionPressed(InputActions.ToggleFirstPerson))
		{
			ToggleFirstPerson();
		}

		// Ctrl Lock Toggle
		if (CanLock && @event.IsActionPressed(InputActions.CtrlLock) && !IsFirstPerson && ClientSettingsService.Instance.Get<bool>(ClientSettingKeys.General.CtrlLock))
		{
			if (AlwaysLocked) return;
			CtrlLocked = !CtrlLocked;
		}
	}

	private void OnInputEarly(InputEvent @event)
	{
		if (Root.Environment.CurrentCamera != this) return;
		if (!Root.Input.IsGameFocused) return;

		if (@event is InputEventMouseMotion mouseEvent)
		{
			if (Root.Input.IsTouchscreen) return;
			if (_turning && Root.Input.CursorLocked)
			{
				RotateCamera(mouseEvent.Relative);
			}
		}
	}

	private void HandleFreeCam(InputEvent @event)
	{
		if (@event is InputEventMouseButton button)
		{
			if (button.ButtonIndex == MouseButton.Right)
			{
				if (button.Pressed)
				{
					_lastMousePosition = (Vector2I)GDNode.GetViewport().GetMousePosition();
					Input.MouseMode = Input.MouseModeEnum.Captured;
					_isMouseCaptured = true;
				}
				else
				{
					_isMouseCaptured = false;
					Input.MouseMode = Input.MouseModeEnum.Visible;
					Vector2 globalMousePos = GDNode.GetViewport().GetScreenTransform().Origin + _lastMousePosition;
					Input.WarpMouse(globalMousePos);
#if GODOT_WINDOWS
					Input.WarpMouse(globalMousePos); // Workaround for godotengine/godot#119205
#endif

					_deltaPitch = 0;
					_deltaYaw = 0;
				}
			}
			else if (button.Pressed)
			{
				// Handle scroll zoom/speed
				if (button.ButtonIndex == MouseButton.WheelUp)
				{
					if (_isMouseCaptured)
					{
						_moveSpeed = Mathf.Clamp(MathF.Round(_moveSpeed * 2, 1), 2, 1024);
					}
					else
					{
						SnapForward();
					}
				}
				else if (button.ButtonIndex == MouseButton.WheelDown)
				{
					if (_isMouseCaptured)
					{
						_moveSpeed = Mathf.Clamp(MathF.Round(_moveSpeed / 2), 2, 1024);
					}
					else
					{
						SnapBackward();
					}
				}
			}
		}
		else if (_isMouseCaptured)
		{
			if (@event is InputEventMouseMotion motion)
			{
				RotateCamera(motion.ScreenRelative);
			}
		}

		if (@event.IsActionPressed(InputActions.CameraSnapForward))
		{
			SnapForward();
		}
		else if (@event.IsActionPressed(InputActions.CameraSnapBackward))
		{
			SnapBackward();
		}

#if CREATOR
		if (@event.IsActionPressed(InputActions.FreelookGotoTarget))
		{
			MoveToSelected();
		}
#endif
	}

	private void SnapForward()
	{
		Position += Forward * _moveSpeed / 10;
	}

	private void SnapBackward()
	{
		Position += Forward * -_moveSpeed / 10;
	}

	private void ZoomByMagnifyGesture(InputEventMagnifyGesture magnifyGesture)
	{
		float zoomDelta = Mathf.Clamp(magnifyGesture.Factor - 1f, -1f, 1f);

		if (Mathf.IsZeroApprox(zoomDelta))
		{
			return;
		}

		_targetZoom -= ScrollSensitivity * TrackpadPinchZoomSensitivity * zoomDelta;
		LimitZoomDistance();
	}

	private void RotateByPanGesture(InputEventPanGesture panGesture)
	{
		if (Mode != CameraModeEnum.Follow) return;
		if (Root.Input.IsTouchscreen) return;

		RotateCamera(-panGesture.Delta * TrackpadPanSensitivity);
	}

	private void RotateCamera(Vector2 delta, float pitchFactor = -0.004f, float yawFactor = -0.004f)
	{
		_deltaPitch += Mathf.DegToRad(delta.Y * pitchFactor * VerticalSpeed * Sensitivity);
		_deltaYaw += Mathf.DegToRad(delta.X * yawFactor * HorizontalSpeed * Sensitivity);
	}

	public void ReceiveDragTouchInput(InputEventScreenDrag dragEvent)
	{
		RotateCamera(dragEvent.Relative);
	}

	[ScriptMethod]
	public bool IsPositionInView(Vector3 pos)
	{
		return Camera3D.IsPositionInFrustum(pos);
	}

	[ScriptMethod]
	public bool IsPositionBehind(Vector3 pos)
	{
		return Camera3D.IsPositionBehind(pos);
	}

	[ScriptMethod]
	public RayResult? ViewportPointToRay(Vector2 pos, Instance[]? ignoreList = null, float maxDistance = 10000f, uint passthroughMask = 0)
	{
		Viewport viewport = GDNode.GetViewport();
		Vector2 size = viewport.GetVisibleRect().Size;
		Vector2 screenPos = new(pos.X * size.X, pos.Y * size.Y);
		Vector3 rayOrigin = Camera3D.ProjectRayOrigin(screenPos);
		Vector3 rayDir = Camera3D.ProjectRayNormal(screenPos);
		return Root.Environment.Raycast(rayOrigin, rayDir, maxDistance, ignoreList, passthroughMask);
	}

	[ScriptMethod]
	public RayResult? ScreenPointToRay(Vector2 pos, Instance[]? ignoreList = null, float maxDistance = 10000f, uint passthroughMask = 0)
	{
		Vector3 rayOrigin = Camera3D.ProjectRayOrigin(pos);
		Vector3 rayDir = Camera3D.ProjectRayNormal(pos);
		return Root.Environment.Raycast(rayOrigin, rayDir, maxDistance, ignoreList, passthroughMask);
	}

	[ScriptMethod]
	public Vector2 ViewportToScreenPoint(Vector2 pos)
	{
		Viewport viewport = GDNode.GetViewport();
		Vector2 size = viewport.GetVisibleRect().Size;
		return new Vector2(pos.X * size.X, pos.Y * size.Y);
	}

	[ScriptMethod]
	public Vector3 ViewportToWorldPoint(Vector2 pos)
	{
		Viewport viewport = GDNode.GetViewport();
		Vector2 size = viewport.GetVisibleRect().Size;
		Vector2 screenPos = new(pos.X * size.X, pos.Y * size.Y);
		Vector3 origin = Camera3D.ProjectRayOrigin(screenPos);
		Vector3 direction = Camera3D.ProjectRayNormal(screenPos);
		return origin + direction * Camera3D.Near;
	}

	[ScriptMethod]
	public Vector2 WorldToViewportPoint(Vector3 pos)
	{
		Viewport viewport = GDNode.GetViewport();
		Vector2 screenPos = Camera3D.UnprojectPosition(pos);
		Vector2 size = viewport.GetVisibleRect().Size;
		return new Vector2(screenPos.X / size.X, screenPos.Y / size.Y);
	}

	[ScriptMethod]
	public Vector2 WorldToScreenPoint(Vector3 pos)
	{
		Vector2 unprojected = Camera3D.UnprojectPosition(pos);
		return unprojected;
	}

	[ScriptMethod]
	public Vector2 ScreenToViewportPoint(Vector2 pos)
	{
		Viewport viewport = GDNode.GetViewport();
		if (viewport == null)
			return Vector2.Zero;

		Vector2 size = viewport.GetVisibleRect().Size;
		return new Vector2(pos.X / size.X, pos.Y / size.Y);
	}

	[ScriptMethod]
	public Vector3 ScreenToWorldPoint(Vector2 pos)
	{
		Vector3 rayOrigin = Camera3D.ProjectRayOrigin(new(pos.X, pos.Y));
		Vector3 rayDir = Camera3D.ProjectRayNormal(new(pos.X, pos.Y));
		return rayOrigin + rayDir * Camera3D.Near;
	}


#if CREATOR
	public async void MoveToSelected()
	{
		Instance[] targets = [.. Root.CreatorContext.Selections.SelectedInstances];

		if (targets.Length == 0)
			return;

		// Calculate bounding box of all selected instances
		Aabb combinedBounds = new();
		bool first = true;

		foreach (Instance t in targets)
		{
			if (t is Dynamic dyn)
			{
				Aabb bounds = dyn.CalculateBounds();
				if (first)
				{
					combinedBounds = bounds;
					first = false;
				}
				else
				{
					combinedBounds = combinedBounds.Merge(bounds);
				}
			}
		}

		if (first) // No valid bounds found
			return;

		Vector3 center = combinedBounds.GetCenter();
		Vector3 size = combinedBounds.Size;

		float radius = size.Length() * 0.5f;

		float fovRadians = Mathf.DegToRad(FOV);
		float distance = radius / Mathf.Tan(fovRadians * 0.5f);

		distance *= 1.2f;
		distance = Mathf.Max(distance, radius + 2.0f);

		Vector3 currentPos = GDNode3D.GlobalPosition;
		Vector3 toCamera = currentPos - center;

		Vector3 currentDir =
			toCamera.Length() < 0.1f
				? new Vector3(1, 1, 1).Normalized()
				: toCamera.Normalized();

		Vector3 targetPosition = center + currentDir * distance;

		Transform3D targetTransform =
			new Transform3D(Basis.Identity, targetPosition)
				.LookingAt(center, Vector3.Up);

		Quaternion targetRotation =
			targetTransform.Basis.GetRotationQuaternion();

		for (int i = 0; i < 30; i++)
		{
			GDNode3D.GlobalPosition =
				GDNode3D.GlobalPosition.Lerp(targetPosition, 0.15f);

			Quaternion currentRotation =
				GDNode3D.GlobalBasis.GetRotationQuaternion();

			GDNode3D.GlobalBasis = new Basis(
				currentRotation.Slerp(targetRotation, 0.15f)
			);

			await GDNode3D.ToSignal(
				GDNode3D.GetTree(),
				SceneTree.SignalName.ProcessFrame
			);
		}
	}

	public Vector3 GetPlacementPosition(Instance[]? ignoreList = null)
	{
		if (World.Current == null) throw new InvalidOperationException("World is null");
		Transform3D globalTransform = GetGlobalTransform();
		Vector3 origin = globalTransform.Origin;
		// In GoDot the Z axis points to the Camera
		Vector3 direction = -globalTransform.Basis.Z;

		RayResult? hit = GetPlacementRay(ignoreList);

		if (hit != null)
		{
			return hit.Value.Position;
		}
		else
		{
			return origin + direction * 10f;
		}
	}

	public RayResult? GetPlacementRay(Instance[]? ignoreList = null)
	{
		if (World.Current == null) throw new InvalidOperationException("World is null");
		Transform3D globalTransform = GetGlobalTransform();
		Vector3 origin = globalTransform.Origin;
		// In GoDot the Z axis points to the Camera
		Vector3 direction = -globalTransform.Basis.Z;

		return World.Current.Environment.Raycast(origin, direction, 20, ignoreList);
	}
#endif
}
