// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Datamodel;
using Polytoria.Shared;
using System.Collections.Generic;

namespace Polytoria.Client;

/// <summary>
/// Multimesh bridge for Datamodel
/// </summary>
public partial class DatamodelBridge : Node3D
{
	private const float ChunkBaseSize = 128f;
	private const float CoarseChunkSize = 1024f;
	private const int SplitGroupSize = 512;
	private const int InitialBatchCapacity = 64;
	private const float OccluderChunkSize = 64f;
	private const ulong OccluderSettleMsec = 1000;

	private static readonly Transform3D HiddenTransform = Transform3D.Identity.Scaled(Vector3.Zero);

	private World Root = null!;
	public long SeparatedPartCount => _parts.Count - _handles.Count;

	private readonly HashSet<Part> _parts = new(ReferenceEqualityComparer.Instance);
	private readonly Dictionary<Part, PartHandle> _handles = new(ReferenceEqualityComparer.Instance);
	private readonly Dictionary<ChunkKey, ChunkBatch> _batches = [];
	private readonly Dictionary<(Part.PartMaterialEnum, Part.ShapeEnum), int> _groupCounts = [];
	private readonly HashSet<Part> _dirty = new(ReferenceEqualityComparer.Instance);
	private readonly List<Part> _dirtyParts = [];
	private readonly List<PartHandle> _newHandles = [];
	private readonly HashSet<Part> _recheck = new(ReferenceEqualityComparer.Instance);
	private readonly HashSet<ChunkBatch> _attachedBatches = [];
	private Rid _scenario;

	private readonly bool _useOccluders = ProjectSettings.GetSetting("rendering/occlusion_culling/use_occlusion_culling").AsBool();
	private readonly Dictionary<(Vector3I, Rid), OccluderChunk> _occluderChunks = [];
	private readonly HashSet<OccluderChunk> _dirtyOccluders = [];
	private readonly Dictionary<PartHandle, ulong> _settlingOccluders = [];
	private readonly BoxOccluder3D _boxOccluder = new();
	private Vector3[]? _boxVertices;
	private int[]? _boxIndices;
	private ulong _occluderRebuildTime;

	private readonly Dictionary<(Part.PartMaterialEnum, bool), Material> _materials = [];

	private bool isGameReady = false;
	private bool _renderingEnabled;
	private double _shadowBudgetTimer;

	public void Attach(World root, bool manualRebuild = false)
	{
		if (Root != null)
		{
			Root.InstanceEnteredTree -= OnInstanceAdded;
			Root.InstanceExitingTree -= OnInstanceRemoving;
			RenderingServer.FramePreDraw -= OnFramePreDraw;
		}

		Root = root;
		root.Bridge = this;
		_renderingEnabled = !Globals.IsHeadless;
		SetProcess(_renderingEnabled);

		if (!_renderingEnabled)
		{
			return;
		}

		ProcessPriority = 100;

		_scenario = Root.World3D.Scenario;

		root.InstanceEnteredTree += OnInstanceAdded;
		root.InstanceExitingTree += OnInstanceRemoving;
		root.Loaded.Once(OnGameReady);
		RenderingServer.FramePreDraw += OnFramePreDraw;

		if (manualRebuild)
		{
			foreach (var item in Root.Environment.GetDescendants())
			{
				if (item is Part p)
				{
					AddPart(p);
				}
			}
		}
	}

	public override void _ExitTree()
	{
		if (Root != null)
		{
			if (_renderingEnabled)
			{
				Root.InstanceEnteredTree -= OnInstanceAdded;
				Root.InstanceExitingTree -= OnInstanceRemoving;
				Root.Loaded.Disconnect(OnGameReady);
				RenderingServer.FramePreDraw -= OnFramePreDraw;

				// Cleanup parts
				foreach (Part item in new List<Part>(_parts))
				{
					RemovePart(item);
				}

				foreach (OccluderChunk chunk in _occluderChunks.Values)
				{
					chunk.Free();
				}

				_dirty.Clear();
				_recheck.Clear();
				_occluderChunks.Clear();
				_dirtyOccluders.Clear();
			}

			Root.Bridge = null!;
		}
		base._ExitTree();
	}

	private Material GetMaterial(Part.PartMaterialEnum partMaterial, bool isTransparent)
	{
		if (_materials.TryGetValue((partMaterial, isTransparent), out Material? mat))
		{
			return mat;
		}

		mat = Globals.LoadMaterial(partMaterial, isTransparent ? 0f : 1f) ?? throw new System.Exception("Unknown material: " + partMaterial.ToString());
		if (mat is StandardMaterial3D sm)
		{
			sm.VertexColorUseAsAlbedo = true;
			sm.VertexColorIsSrgb = true;
			sm.Uv1WorldTriplanar = true;

			sm.Transparency = isTransparent ? BaseMaterial3D.TransparencyEnum.Alpha : BaseMaterial3D.TransparencyEnum.Disabled;

			sm.RoughnessTexture = null;

			// Disable some property for mobile for performance
#if GODOT_MOBILE
			sm.NormalTexture = null;
			sm.DetailEnabled = false;
			sm.AOTexture = null;
#endif
		}

		_materials.Add((partMaterial, isTransparent), mat);

		return mat;
	}

	public override void _Process(double delta)
	{
		Dynamic.FlushTransformUpdates();
		if (!_renderingEnabled) return;

		_shadowBudgetTimer -= delta;
		if ((_shadowBudgetTimer <= 0 || Light.ShadowBudgetDirty) && Root.SessionType != World.SessionTypeEnum.Creator && GetViewport()?.GetCamera3D() is Camera3D camera)
		{
			_shadowBudgetTimer = Light.UpdateShadowBudget(camera.GlobalPosition) ? 0 : 0.25;
		}

		TrackSettledOccluders();
		UpdateDirtyParts();
	}

	private void UpdateDirtyParts()
	{
		if (_dirty.Count == 0) return;

		_newHandles.Clear();
		_dirtyParts.Clear();
		_dirtyParts.AddRange(_dirty);
		_dirty.Clear();

		foreach (Part part in _dirtyParts)
		{
			_handles.TryGetValue(part, out PartHandle? handle);

			if (!_recheck.Remove(part))
			{
				if (handle == null || part.IsDeleted || !IsInstanceValid(part.GDNode3D)) continue;

				Transform3D moved = part.GetGlobalTransform();
				if (moved == handle.Transform) continue;

				UpdateHandle(handle, GetKeyForPart(part, moved.Origin, handle.Key.Scenario, handle.Key.IsAttached), moved);
				continue;
			}

			if (!IsPartEligible(part))
			{
				if (handle != null) RemoveHandle(handle);
				continue;
			}

			Transform3D transform = part.GetGlobalTransform();
			ChunkKey key = GetKeyForPart(part, transform.Origin);

			if (handle == null)
			{
				_newHandles.Add(new PartHandle { Part = part, Key = key, Transform = transform, Color = part.Color });
				UpdateGroupCount(key, 1);
			}
			else
			{
				UpdateHandle(handle, key, transform);
			}
		}

		// The chunk size depends on the size of the group, so the keys are only final once all new parts are counted
		foreach (PartHandle handle in _newHandles)
		{
			AddToBatch(handle, GetKeyForPart(handle.Part, handle.Transform.Origin, handle.Key.Scenario, handle.Key.IsAttached));
			UpdateOccluder(handle, false);

			_parts.Add(handle.Part);
			_handles.Add(handle.Part, handle);
		}
	}

	private void UpdateHandle(PartHandle handle, ChunkKey key, Transform3D transform)
	{
		bool moved = transform != handle.Transform;
		bool recolored = handle.Part.Color != handle.Color;
		handle.Transform = transform;
		handle.Color = handle.Part.Color;

		if (!key.Equals(handle.Key))
		{
			UpdateGroupCount(handle.Key, -1);
			UpdateGroupCount(key, 1);
			RemoveFromBatch(handle);
			AddToBatch(handle, key);
		}
		else
		{
			if (moved) UploadTransform(handle);
			if (recolored) UploadColor(handle);
		}

		UpdateOccluder(handle, moved);
	}

	private void OnFramePreDraw()
	{
		// Parts added after _Process must not miss the frame, a thumbnail is only drawn once
		UpdateDirtyParts();

		if (_dirtyOccluders.Count != 0 && Time.GetTicksMsec() >= _occluderRebuildTime)
		{
			foreach (OccluderChunk chunk in _dirtyOccluders)
			{
				RebuildOccluder(chunk);
			}
			_dirtyOccluders.Clear();
		}

		foreach (ChunkBatch batch in _attachedBatches)
		{
			foreach (PartHandle handle in batch.Handles)
			{
				Part part = handle.Part;
				bool visible = IsInstanceValid(part.GDNode3D) && part.GDNode3D.IsVisibleInTree();
				Transform3D transform = visible ? part.GetGlobalTransform() : HiddenTransform;
				if (transform == handle.Transform) continue;

				handle.Transform = transform;
				UploadTransform(handle);
			}
		}
	}

	private ChunkKey GetKeyForPart(Part part, Vector3 position)
	{
		Rid scenario = part.GDNode3D.GetWorld3D()?.Scenario ?? _scenario;
		return GetKeyForPart(part, position, scenario, IsPartAttached(part));
	}

	private ChunkKey GetKeyForPart(Part part, Vector3 position, Rid scenario, bool isAttached)
	{
		bool isDynamic = !part.Anchored || isAttached;
		bool split = !isDynamic && _groupCounts.GetValueOrDefault((part.Material, part.Shape)) >= SplitGroupSize;
		Vector3I coord = isAttached ? Vector3I.Zero : GetChunkCoord(position, split ? ChunkBaseSize : CoarseChunkSize);

		return new ChunkKey(coord, part.Material, part.Shape, part.Color.A < 1f, part.CastShadows, isDynamic, isAttached, scenario);
	}

	private static Vector3I GetChunkCoord(Vector3 position, float size)
	{
		Vector3 pos = position + new Vector3(size * 0.5f, size * 0.5f, size * 0.5f);
		return new(
			Mathf.FloorToInt(pos.X / size),
			Mathf.FloorToInt(pos.Y / size),
			Mathf.FloorToInt(pos.Z / size));
	}

	private static void UploadTransform(PartHandle handle)
	{
		handle.Batch.MultiMesh.SetInstanceTransform(handle.Index, handle.Transform);
	}

	private static void UploadColor(PartHandle handle)
	{
		Color color = Globals.RenderingMethod == "gl_compatibility" ? handle.Color : handle.Color.SrgbToLinear();
		handle.Batch.MultiMesh.SetInstanceColor(handle.Index, color);
	}

	private void OnInstanceAdded(Instance instance)
	{
		if (instance is Part part)
		{
			AddPart(part);
		}
	}

	private void OnInstanceRemoving(Instance instance)
	{
		if (instance is Part part)
		{
			RemovePart(part);
		}
	}

	private void OnGameReady()
	{
		isGameReady = true;

		foreach (Part part in _parts)
		{
			QueuePart(part, true);
		}
	}

	private void RemoveHandle(PartHandle handle)
	{
		_handles.Remove(handle.Part);
		UpdateGroupCount(handle.Key, -1);
		UntrackOccluder(handle);
		RemoveFromBatch(handle);
	}

	private void AddToBatch(PartHandle handle, ChunkKey key)
	{
		if (!_batches.TryGetValue(key, out var batch))
		{
			(Godot.Mesh mesh, _) = Globals.LoadShape(key.Shape.ToString());

			MultiMesh mm = new()
			{
				Mesh = mesh,
				TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
				UseColors = true,
				InstanceCount = InitialBatchCapacity,
				VisibleInstanceCount = 0
			};

			Rid rid = RenderingServer.InstanceCreate();
			RenderingServer.InstanceSetScenario(rid, key.Scenario);
			RenderingServer.InstanceSetBase(rid, mm.GetRid());
			RenderingServer.InstanceSetTransform(rid, Transform3D.Identity);
			RenderingServer.InstanceGeometrySetCastShadowsSetting(rid, key.CastShadows ? RenderingServer.ShadowCastingSetting.On : RenderingServer.ShadowCastingSetting.Off);

			Material mat = GetMaterial(key.Material, key.IsTransparent);
			RenderingServer.InstanceGeometrySetMaterialOverride(rid, mat.GetRid());

			batch = new ChunkBatch
			{
				Key = key,
				MultiMesh = mm,
				Rid = rid,
				Capacity = InitialBatchCapacity,
				Handles = new List<PartHandle>(InitialBatchCapacity)
			};

			_batches.Add(key, batch);
			if (key.IsAttached)
			{
				_attachedBatches.Add(batch);
			}
		}

		int index = batch.Handles.Count;
		ResizeBatch(batch, index + 1);

		batch.Handles.Add(handle);
		batch.MultiMesh.VisibleInstanceCount = index + 1;

		handle.Key = key;
		handle.Batch = batch;
		handle.Index = index;
		UploadTransform(handle);
		UploadColor(handle);
	}

	private void UpdateGroupCount(ChunkKey key, int delta)
	{
		if (key.IsDynamic) return;

		(Part.PartMaterialEnum, Part.ShapeEnum) group = (key.Material, key.Shape);
		int count = _groupCounts.GetValueOrDefault(group) + delta;

		if (count <= 0)
		{
			_groupCounts.Remove(group);
		}
		else
		{
			_groupCounts[group] = count;
		}
	}

	private void RemoveFromBatch(PartHandle handle)
	{
		ChunkBatch batch = handle.Batch;
		int lastIndex = batch.Handles.Count - 1;

		if (handle.Index != lastIndex)
		{
			PartHandle last = batch.Handles[lastIndex];
			batch.Handles[handle.Index] = last;
			last.Index = handle.Index;
			UploadTransform(last);
			UploadColor(last);
		}

		batch.Handles.RemoveAt(lastIndex);
		batch.MultiMesh.VisibleInstanceCount = lastIndex;

		if (lastIndex == 0)
		{
			RenderingServer.FreeRid(batch.Rid);
			batch.MultiMesh.Dispose();
			_batches.Remove(batch.Key);
			_attachedBatches.Remove(batch);
		}
	}

	private static void ResizeBatch(ChunkBatch batch, int target)
	{
		if (target <= batch.Capacity) return;

		while (batch.Capacity < target)
		{
			batch.Capacity *= 2;
		}

		batch.MultiMesh.InstanceCount = batch.Capacity;

		// changing instancecount wipes multimesh data
		foreach (PartHandle handle in batch.Handles)
		{
			UploadTransform(handle);
			UploadColor(handle);
		}
	}

	public void AddPart(Part part)
	{
		if (!_renderingEnabled) return;

		_parts.Add(part);
		QueuePart(part, true);
	}

	internal void OnPartPropertyChanged(Part part, string propertyName)
	{
		if (!isGameReady) return;

		bool recheck;
		switch (propertyName)
		{
			case nameof(Part.Color) or nameof(Part.Material) or nameof(Part.Shape) or nameof(Part.CastShadows)
				or nameof(Part.Anchored) or nameof(Part.IsHidden):
				recheck = true;
				break;
			case nameof(Part.Position) or nameof(Part.Rotation) or nameof(Part.Size)
				or nameof(Part.LocalPosition) or nameof(Part.LocalRotation) or nameof(Part.LocalSize)
				or nameof(Part.Quaternion) or nameof(Part.LocalQuaternion):
				recheck = false;
				break;
			default:
				// Any change brings back a part that should be drawn but isn't
				if (_handles.ContainsKey(part)) return;
				recheck = true;
				break;
		}

		if (PT.IsMainThread())
		{
			QueuePart(part, recheck);
		}
		else
		{
			QueuePartOnMainThread(part, recheck);
		}
	}

	private void QueuePart(Part part, bool recheck)
	{
		_dirty.Add(part);
		if (recheck) _recheck.Add(part);
	}

	// Separate from the caller, which would otherwise allocate the closure on every change
	private void QueuePartOnMainThread(Part part, bool recheck)
	{
		PT.CallOnMainThread(() => QueuePart(part, recheck));
	}

	public void MarkMoved(Part part)
	{
		if (!isGameReady) return;
		MarkMovedTree(part);
	}

	private void MarkMovedTree(Instance instance)
	{
		if (instance is Part part && _handles.ContainsKey(part))
		{
			_dirty.Add(part);
		}

		foreach (Instance child in instance.Children)
		{
			MarkMovedTree(child);
		}
	}

	internal void MarkTransformDirty(Part part)
	{
		if (isGameReady && _handles.ContainsKey(part)) _dirty.Add(part);
	}

	public void MarkDirty(Part part)
	{
		if (!isGameReady) return;
		QueuePart(part, true);
	}

	public void RemovePart(Part part)
	{
		if (!_renderingEnabled) return;

		_parts.Remove(part);
		if (_handles.TryGetValue(part, out PartHandle? handle)) RemoveHandle(handle);
	}

	private static bool IsPartAttached(Part part) => part.IsHeld || part.IsDescendantOfClass<Camera>();

	public static bool IsPartEligible(Part part)
	{
		if (part.IsHidden || part.IsInTemporary) return false;
		if (!IsInstanceValid(part.GDNode3D) || !part.GDNode3D.IsInsideTree()) return false;
		if (part.IsDeleted) return false;
		// Scripts can assign numbers that are not in the enum, there is no mesh or material for those
		if (!System.Enum.IsDefined(part.Material) || !System.Enum.IsDefined(part.Shape)) return false;
		return true;
	}

	private static bool IsOccluder(ChunkKey key, Transform3D transform)
	{
		if (key.IsDynamic || key.IsAttached || key.IsTransparent || key.Shape != Part.ShapeEnum.Brick) return false;

		Vector3 size = transform.Basis.Scale.Abs();
		float largest = Mathf.Max(size.X, Mathf.Max(size.Y, size.Z));
		float middle = size.X + size.Y + size.Z - largest - Mathf.Min(size.X, Mathf.Min(size.Y, size.Z));

		return middle >= 1f && middle * largest >= 16f;
	}

	private void UpdateOccluder(PartHandle handle, bool moved)
	{
		if (!_useOccluders) return;

		if (!IsOccluder(handle.Key, handle.Transform))
		{
			UntrackOccluder(handle);
			return;
		}

		bool settling = _settlingOccluders.ContainsKey(handle);
		if (moved && (settling || handle.Occluder != null))
		{
			// A moving part would rebuild its chunk every frame, so it only occludes again once it rests
			UntrackOccluder(handle);
			_settlingOccluders[handle] = Time.GetTicksMsec() + OccluderSettleMsec;
		}
		else if (!settling && handle.Occluder?.Scenario != handle.Key.Scenario)
		{
			UntrackOccluder(handle);
			TrackOccluder(handle);
		}
	}

	private void TrackSettledOccluders()
	{
		if (_settlingOccluders.Count == 0) return;

		ulong now = Time.GetTicksMsec();
		foreach ((PartHandle handle, ulong settleTime) in _settlingOccluders)
		{
			if (now < settleTime) continue;

			_settlingOccluders.Remove(handle);
			TrackOccluder(handle);
		}
	}

	private void TrackOccluder(PartHandle handle)
	{
		Vector3I coord = GetChunkCoord(handle.Transform.Origin, OccluderChunkSize);
		Rid scenario = handle.Key.Scenario;

		if (!_occluderChunks.TryGetValue((coord, scenario), out OccluderChunk? chunk))
		{
			chunk = new OccluderChunk { Coord = coord, Scenario = scenario };
			_occluderChunks.Add((coord, scenario), chunk);
		}

		if (_dirtyOccluders.Count == 0)
		{
			_occluderRebuildTime = Time.GetTicksMsec() + 300;
		}

		chunk.Handles.Add(handle);
		handle.Occluder = chunk;
		_dirtyOccluders.Add(chunk);
	}

	private void UntrackOccluder(PartHandle handle)
	{
		_settlingOccluders.Remove(handle);
		if (handle.Occluder == null) return;

		handle.Occluder.Handles.Remove(handle);
		_dirtyOccluders.Add(handle.Occluder);
		_occluderRebuildTime = 0;
		handle.Occluder = null;
	}

	private void RebuildOccluder(OccluderChunk chunk)
	{
		if (chunk.Handles.Count == 0)
		{
			chunk.Free();
			_occluderChunks.Remove((chunk.Coord, chunk.Scenario));
			return;
		}

		_boxVertices ??= _boxOccluder.GetVertices();
		_boxIndices ??= _boxOccluder.GetIndices();
		Vector3[] vertices = new Vector3[chunk.Handles.Count * _boxVertices.Length];
		int[] indices = new int[chunk.Handles.Count * _boxIndices.Length];
		int vertexCount = 0;
		int indexCount = 0;

		foreach (PartHandle handle in chunk.Handles)
		{
			foreach (int index in _boxIndices)
			{
				indices[indexCount++] = vertexCount + index;
			}

			foreach (Vector3 vertex in _boxVertices)
			{
				vertices[vertexCount++] = handle.Transform * vertex;
			}
		}

		if (!chunk.Occluder.IsValid)
		{
			chunk.Occluder = RenderingServer.OccluderCreate();
			chunk.Instance = RenderingServer.InstanceCreate2(chunk.Occluder, chunk.Scenario);
		}

		RenderingServer.OccluderSetMesh(chunk.Occluder, vertices, indices);
	}

	/// <summary>
	/// A batched part. Transform and Color are the values last sent to the multimesh
	/// </summary>
	private class PartHandle
	{
		public required Part Part;
		public ChunkKey Key;
		public ChunkBatch Batch = null!;
		public int Index;
		public Transform3D Transform;
		public Color Color;
		public OccluderChunk? Occluder;
	}

	private record struct ChunkKey(
		Vector3I Coord,
		Part.PartMaterialEnum Material,
		Part.ShapeEnum Shape,
		bool IsTransparent,
		bool CastShadows,
		bool IsDynamic,
		bool IsAttached,
		Rid Scenario);

	private class ChunkBatch
	{
		public ChunkKey Key;
		public MultiMesh MultiMesh = null!;
		public Rid Rid;
		public int Capacity;
		public List<PartHandle> Handles = [];
	}

	private class OccluderChunk
	{
		public Vector3I Coord;
		public Rid Scenario;
		public Rid Occluder;
		public Rid Instance;
		public HashSet<PartHandle> Handles = [];

		public void Free()
		{
			if (Instance.IsValid) RenderingServer.FreeRid(Instance);
			if (Occluder.IsValid) RenderingServer.FreeRid(Occluder);
		}
	}
}
