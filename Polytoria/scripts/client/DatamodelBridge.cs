// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Datamodel;
using Polytoria.Shared;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Polytoria.Client;

/// <summary>
/// Multimesh bridge for Datamodel
/// </summary>
public partial class DatamodelBridge : Node3D
{
	private const float ChunkBaseSize = 128f;
	private const float CoarseChunkSize = 1024f;
	private const int SplitGroupSize = 512;

	private World Root = null!;
	public long SeparatedPartCount => _unbatched.Count;

	private readonly Dictionary<Part, PartHandle> _handles = new(ReferenceEqualityComparer.Instance);
	private readonly Dictionary<ChunkKey, ChunkBatch> _batches = [];
	private readonly Dictionary<(Part.PartMaterialEnum, Part.ShapeEnum), int> _groupCounts = [];
	[Flags]
	private enum PartChange : byte { Transform = 1, Color = 2, Recheck = 4 }
	private readonly Dictionary<Part, PartChange> _dirty = new(ReferenceEqualityComparer.Instance);
	private readonly List<KeyValuePair<Part, PartChange>> _dirtyParts = [];
	private readonly HashSet<Part> _unbatched = new(ReferenceEqualityComparer.Instance);
	private readonly HashSet<ChunkBatch> _attachedBatches = [];
	private Rid _scenario;

	private readonly bool _useOccluders = ProjectSettings.GetSetting("rendering/occlusion_culling/use_occlusion_culling").AsBool();
	private readonly Dictionary<(Vector3I, Rid), OccluderChunk> _occluderChunks = [];
	private readonly Dictionary<Part, OccluderChunk> _partOccluders = new(ReferenceEqualityComparer.Instance);
	private readonly HashSet<OccluderChunk> _dirtyOccluders = [];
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

				_unbatched.Clear();

				// The entire world is going away. No need to compact each batch slot by slot.
				foreach (ChunkBatch batch in _batches.Values)
				{
					batch.Free();
				}
				_batches.Clear();
				_attachedBatches.Clear();
				_handles.Clear();
				_groupCounts.Clear();

				foreach (OccluderChunk chunk in _occluderChunks.Values)
				{
					chunk.Free();
				}

				_dirty.Clear();
				_dirtyParts.Clear();
				_occluderChunks.Clear();
				_partOccluders.Clear();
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

		mat = Globals.LoadMaterial(partMaterial, isTransparent ? 0f : 1f) ?? throw new Exception("Unknown material: " + partMaterial.ToString());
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

		if (!isGameReady) return;
		if (_dirty.Count == 0) return;

		_dirtyParts.AddRange(_dirty);
		_dirty.Clear();

		try
		{
			foreach ((Part part, PartChange changes) in _dirtyParts)
			{
				UpdatePart(part, changes);
			}
		}
		finally
		{
			_dirtyParts.Clear();
		}
	}

	private void UpdatePart(Part part, PartChange changes)
	{
		bool inBatch = _handles.TryGetValue(part, out PartHandle handle);
		if (changes == PartChange.Transform)
		{
			if (!inBatch || part.IsDeleted || !IsInstanceValid(part.GDNode3D)) return;

			UntrackOccluder(part);
			Transform3D transform = part.GetGlobalTransform();
			ChunkKey movedKey = GetKeyForPart(part, transform.Origin, handle.Key.Scenario, handle.Key.IsAttached);
			if (!movedKey.Equals(handle.Key))
			{
				RemoveFromBatch(part);
				AddToBatch(part, movedKey, transform);
			}
			else
			{
				// A later non-transform edit should reconsider static occlusion after movement.
				if (_useOccluders && !handle.Key.IsDynamic && !handle.Moved)
					_handles[part] = handle with { Moved = true };
				handle.Batch.MultiMesh.SetInstanceTransform(handle.Index, transform);
			}
			return;
		}

		if (!IsPartEligible(part))
		{
			if (inBatch)
			{
				RemoveFromBatch(part);
				_unbatched.Add(part);
			}
			return;
		}

		// A pure tint change within a transparency group leaves geometry and occluders intact.
		// Combined edits and opacity transitions must still go through the full key check.
		if (changes == PartChange.Color && inBatch && !handle.Moved &&
			(part.Color.A < 1f) == handle.Key.IsTransparent && handle.Split == ShouldSplit(part, handle.Key.IsDynamic))
		{
			handle.Batch.MultiMesh.SetInstanceColor(handle.Index, GetInstanceColor(part));
			return;
		}

		Transform3D global = part.GetGlobalTransform();
		ChunkKey newKey = GetKeyForPart(part, global);
		if (!inBatch)
		{
			AddToBatch(part, newKey, global);
		}
		else if (!newKey.Equals(handle.Key))
		{
			RemoveFromBatch(part);
			AddToBatch(part, newKey, global);
		}
		else
		{
			bool split = ShouldSplit(part, newKey.IsDynamic);
			if (handle.Moved || handle.Split != split)
				_handles[part] = handle with { Moved = false, Split = split };
			handle.Batch.MultiMesh.SetInstanceTransform(handle.Index, global);
			handle.Batch.MultiMesh.SetInstanceColor(handle.Index, GetInstanceColor(part));
			TrackOccluder(part, newKey, global);
		}
	}

	private void OnFramePreDraw()
	{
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
			for (int i = 0; i < batch.Count; i++)
			{
				Part part = batch.Parts[i];
				if (!IsInstanceValid(part.GDNode3D) || !part.GDNode3D.IsVisibleInTree())
				{
					batch.MultiMesh.SetInstanceTransform(i, default);
					continue;
				}

				batch.MultiMesh.SetInstanceTransform(i, part.GetGlobalTransform());
			}
		}
	}

	private ChunkKey GetKeyForPart(Part part, in Transform3D global)
	{
		Rid scenario = part.GDNode3D.GetWorld3D()?.Scenario ?? _scenario;
		// An active rigid body can be ahead of its scene node. Preserve the physics position for chunking.
		return GetKeyForPart(part, part.IsFrozen ? global.Origin : part.Position, scenario, IsPartAttached(part));
	}

	private ChunkKey GetKeyForPart(Part part, Vector3 position, Rid scenario, bool isAttached)
	{
		bool isDynamic = !part.Anchored || isAttached;
		bool split = ShouldSplit(part, isDynamic);
		Vector3I coord = isAttached ? Vector3I.Zero : GetChunkCoord(position, split ? ChunkBaseSize : CoarseChunkSize);

		return new ChunkKey(coord, part.Material, part.Shape, part.Color.A < 1f, part.CastShadows, isDynamic, isAttached, scenario);
	}

	private bool ShouldSplit(Part part, bool isDynamic) =>
		!isDynamic && _groupCounts.GetValueOrDefault((part.Material, part.Shape)) >= SplitGroupSize;

	private static Vector3I GetChunkCoord(Vector3 position, float size)
	{
		Vector3 pos = position + new Vector3(size * 0.5f, size * 0.5f, size * 0.5f);
		return new(
			Mathf.FloorToInt(pos.X / size),
			Mathf.FloorToInt(pos.Y / size),
			Mathf.FloorToInt(pos.Z / size));
	}

	private static Color GetInstanceColor(Part part)
	{
		return Globals.RenderingMethod == "gl_compatibility" ? part.Color : part.Color.SrgbToLinear();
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

		foreach (Part part in _unbatched)
		{
			if (!part.IsHidden)
			{
				QueueChange(part, PartChange.Recheck);
			}
		}
	}

	private void AddToBatch(Part part, ChunkKey key, in Transform3D transform)
	{
		if (!_batches.TryGetValue(key, out var batch))
		{
			(Godot.Mesh mesh, _) = Globals.LoadShape(part.Shape.ToString());

			MultiMesh mm = new()
			{
				Mesh = mesh,
				TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
				UseColors = true,
				InstanceCount = ChunkBatch.InitialCapacity,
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
			};

			_batches.Add(key, batch);
			if (key.IsAttached)
			{
				_attachedBatches.Add(batch);
			}
		}

		int index = batch.Count;
		ResizeBatch(batch, index + 1);

		batch.Parts.Add(part);
		batch.MultiMesh.VisibleInstanceCount = batch.Count;

		batch.MultiMesh.SetInstanceTransform(index, transform);
		batch.MultiMesh.SetInstanceColor(index, GetInstanceColor(part));

		_unbatched.Remove(part);
		_handles[part] = new PartHandle(batch, index, ShouldSplit(part, key.IsDynamic));

		TrackOccluder(part, key, transform);
		UpdateGroupCount(key.Material, key.Shape, key.IsDynamic, 1);
	}

	private void UpdateGroupCount(Part.PartMaterialEnum material, Part.ShapeEnum shape, bool isDynamic, int delta)
	{
		if (isDynamic) return;

		(Part.PartMaterialEnum, Part.ShapeEnum) group = (material, shape);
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

	private void RemoveFromBatch(Part part)
	{
		if (!_handles.Remove(part, out PartHandle handle)) return;
		UntrackOccluder(part);

		ChunkBatch batch = handle.Batch;

		int index = handle.Index;
		int lastIndex = batch.Count - 1;

		if (index != lastIndex)
		{
			Part lastPart = batch.Parts[lastIndex];
			batch.Parts[index] = lastPart;

			_handles[lastPart] = _handles[lastPart] with { Index = index };

			// The last node may already be leaving the tree during bulk removal.
			bool inTree = IsInstanceValid(lastPart.GDNode3D) && lastPart.GDNode3D.IsInsideTree();
			batch.MultiMesh.SetInstanceTransform(index, inTree ? lastPart.GetGlobalTransform() : default);
			batch.MultiMesh.SetInstanceColor(index, GetInstanceColor(lastPart));
		}

		batch.Parts.RemoveAt(lastIndex);
		batch.MultiMesh.VisibleInstanceCount = batch.Count;

		UpdateGroupCount(batch.Key.Material, batch.Key.Shape, batch.Key.IsDynamic, -1);

		if (batch.Count == 0)
		{
			batch.Free();
			_batches.Remove(handle.Key);
			_attachedBatches.Remove(batch);
		}
	}

	private static void ResizeBatch(ChunkBatch batch, int target)
	{
		// The list and the MultiMesh always grow together. Resizing wipes GPU instance data.
		if (target <= batch.Parts.Capacity) return;
		batch.MultiMesh.InstanceCount = batch.Parts.EnsureCapacity(target);
		for (int i = 0; i < batch.Count; i++)
		{
			var p = batch.Parts[i];
			batch.MultiMesh.SetInstanceTransform(i, p.GetGlobalTransform());
			batch.MultiMesh.SetInstanceColor(i, GetInstanceColor(p));
		}
	}

	public void AddPart(Part part)
	{
		if (!_renderingEnabled) return;
		if (_handles.ContainsKey(part)) return;
		if (!IsPartEligible(part))
		{
			_unbatched.Add(part);
			return;
		}

		Transform3D transform = part.GetGlobalTransform();
		AddToBatch(part, GetKeyForPart(part, transform), transform);

		QueueChange(part, PartChange.Recheck);
	}

	internal void OnPartPropertyChanged(Part part, string name)
	{
		if (!isGameReady || (!_handles.ContainsKey(part) && !_unbatched.Contains(part))) return;

		PartChange change = name switch
		{
			nameof(Part.Color) => PartChange.Color,
			nameof(Dynamic.Position) or nameof(Dynamic.Rotation) or nameof(Dynamic.Size)
				or nameof(Dynamic.LocalPosition) or nameof(Dynamic.LocalRotation) or nameof(Dynamic.LocalSize)
				or nameof(Dynamic.Quaternion) or nameof(Dynamic.LocalQuaternion) => PartChange.Transform,
			_ => PartChange.Recheck,
		};
		QueueChange(part, change);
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
			QueueChange(part, PartChange.Transform);
		}

		foreach (Instance child in instance.Children)
		{
			MarkMovedTree(child);
		}
	}

	public void MarkDirty(Part part)
	{
		if (!isGameReady) return;

		QueueChange(part, PartChange.Recheck);
	}

	private void QueueChange(Part part, PartChange change)
	{
		CollectionsMarshal.GetValueRefOrAddDefault(_dirty, part, out _) |= change;
	}

	public void RemovePart(Part part)
	{
		if (!_renderingEnabled) return;

		_dirty.Remove(part);
		_unbatched.Remove(part);
		RemoveFromBatch(part);
	}

	private static bool IsPartAttached(Part part) => part.IsHeld || part.IsDescendantOfClass<Camera>();

	public static bool IsPartEligible(Part part)
	{
		if (part.IsHidden || part.IsInTemporary) return false;
		if (!IsInstanceValid(part.GDNode3D) || !part.GDNode3D.IsInsideTree()) return false;
		if (part.IsDeleted) return false;
		return true;
	}

	private static bool IsOccluder(ChunkKey key, in Transform3D transform)
	{
		if (key.IsDynamic || key.IsAttached || key.IsTransparent || key.Shape != Part.ShapeEnum.Brick) return false;

		Vector3 size = transform.Basis.Scale.Abs();
		float largest = Mathf.Max(size.X, Mathf.Max(size.Y, size.Z));
		float middle = size.X + size.Y + size.Z - largest - Mathf.Min(size.X, Mathf.Min(size.Y, size.Z));

		return middle >= 1f && middle * largest >= 16f;
	}

	private void TrackOccluder(Part part, ChunkKey key, in Transform3D transform)
	{
		if (!_useOccluders) return;

		if (!IsOccluder(key, transform))
		{
			UntrackOccluder(part);
			return;
		}

		Vector3I coord = GetChunkCoord(transform.Origin, 64f);
		if (_partOccluders.TryGetValue(part, out OccluderChunk? current) && (current.Coord != coord || current.Scenario != key.Scenario))
		{
			UntrackOccluder(part);
		}

		if (!_occluderChunks.TryGetValue((coord, key.Scenario), out OccluderChunk? chunk))
		{
			chunk = new OccluderChunk { Coord = coord, Scenario = key.Scenario };
			_occluderChunks.Add((coord, key.Scenario), chunk);
		}

		if (_dirtyOccluders.Count == 0)
		{
			_occluderRebuildTime = Time.GetTicksMsec() + 300;
		}

		chunk.Parts.Add(part);
		_partOccluders[part] = chunk;
		_dirtyOccluders.Add(chunk);
	}

	private void UntrackOccluder(Part part)
	{
		if (_partOccluders.Remove(part, out OccluderChunk? chunk))
		{
			chunk.Parts.Remove(part);
			_dirtyOccluders.Add(chunk);
			_occluderRebuildTime = 0;
		}
	}

	private void RebuildOccluder(OccluderChunk chunk)
	{
		if (chunk.Parts.Count == 0)
		{
			chunk.Free();
			_occluderChunks.Remove((chunk.Coord, chunk.Scenario));
			return;
		}

		if (_boxVertices == null || _boxIndices == null)
		{
			using BoxOccluder3D box = new();
			_boxVertices = box.GetVertices();
			_boxIndices = box.GetIndices();
		}

		Vector3[] vertices = ArrayPool<Vector3>.Shared.Rent(chunk.Parts.Count * _boxVertices.Length);
		int[] indices = ArrayPool<int>.Shared.Rent(chunk.Parts.Count * _boxIndices.Length);
		try
		{
			int vertexOffset = 0;
			int indexOffset = 0;
			foreach (Part part in chunk.Parts)
			{
				Transform3D transform = part.GetGlobalTransform();

				foreach (int index in _boxIndices)
				{
					indices[indexOffset++] = vertexOffset + index;
				}

				foreach (Vector3 vertex in _boxVertices)
				{
					vertices[vertexOffset++] = transform * vertex;
				}
			}

			if (!chunk.Occluder.IsValid)
			{
				chunk.Occluder = RenderingServer.OccluderCreate();
				chunk.Instance = RenderingServer.InstanceCreate2(chunk.Occluder, chunk.Scenario);
			}

			RenderingServer.OccluderSetMesh(chunk.Occluder, vertices.AsSpan(0, vertexOffset), indices.AsSpan(0, indexOffset));
		}
		finally
		{
			ArrayPool<Vector3>.Shared.Return(vertices);
			ArrayPool<int>.Shared.Return(indices);
		}
	}

	private readonly record struct PartHandle(ChunkBatch Batch, int Index, bool Split, bool Moved = false)
	{
		public ChunkKey Key => Batch.Key;
	}

	private readonly record struct ChunkKey(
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
		public const int InitialCapacity = 64;
		public readonly List<Part> Parts = new(InitialCapacity);
		public int Count => Parts.Count;

		public void Free()
		{
			RenderingServer.FreeRid(Rid);
			MultiMesh.Dispose();
		}
	}

	private class OccluderChunk
	{
		public Vector3I Coord;
		public Rid Scenario;
		public Rid Occluder;
		public Rid Instance;
		public HashSet<Part> Parts = new(ReferenceEqualityComparer.Instance);

		public void Free()
		{
			if (Instance.IsValid) RenderingServer.FreeRid(Instance);
			if (Occluder.IsValid) RenderingServer.FreeRid(Occluder);
		}
	}
}
