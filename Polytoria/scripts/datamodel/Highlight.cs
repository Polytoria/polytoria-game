// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Shared;
using System;
using System.Collections.Generic;

namespace Polytoria.Datamodel;

[Instantiable]
public sealed partial class Highlight : Instance
{
	private static Shader? _fillShader;
	private static Shader FillShader => _fillShader ??= GD.Load<Shader>("res://resources/shaders/effects/highlight_fill.gdshader");

	private static Shader? _fillOnTopShader;
	private static Shader FillOnTopShader => _fillOnTopShader ??= GD.Load<Shader>("res://resources/shaders/effects/highlight_fill_ontop.gdshader");

	private static Shader? _outlineShader;
	private static Shader OutlineShader => _outlineShader ??= GD.Load<Shader>("res://resources/shaders/effects/highlight_outline.gdshader");

	private static Shader? _outlineOnTopShader;
	private static Shader OutlineOnTopShader => _outlineOnTopShader ??= GD.Load<Shader>("res://resources/shaders/effects/highlight_outline_ontop.gdshader");

	private static readonly HashSet<Highlight> _allHighlights = [];
	public static IReadOnlyCollection<Highlight> ActiveHighlights => _allHighlights;
	private static bool _hierarchyRefreshScheduled;

	internal static void ScheduleHierarchyRefresh()
	{
		if (_allHighlights.Count == 0 || Globals.IsHeadless || !Globals.UseNodes)
		{
			return;
		}

		if (_hierarchyRefreshScheduled)
		{
			return;
		}

		_hierarchyRefreshScheduled = true;
		Callable.From(BatchedRefresh).CallDeferred();
	}

	/// <summary>
	/// Refresh the highlights after a child of <paramref name="parent"/> was added or removed, if a highlight covers it
	/// </summary>
	internal static void OnHierarchyChanged(Instance parent)
	{
		if (_hierarchyRefreshScheduled || Globals.IsHeadless || !Globals.UseNodes) return;

		foreach (Highlight highlight in _allHighlights)
		{
			if (highlight.Enabled && highlight.Parent is Instance target && (target == parent || parent.IsDescendantOf(target)))
			{
				ScheduleHierarchyRefresh();
				return;
			}
		}
	}

	private static void BatchedRefresh()
	{
		_hierarchyRefreshScheduled = false;
		NotifyHierarchyChanged();
	}

	private static Highlight? FindActiveHighlight(Instance parent)
	{
		foreach (Instance child in parent.Children)
		{
			if (child is Highlight h && h.Enabled && !h.IsDeleted && !h.IsHidden)
			{
				return h;
			}
		}

		foreach (Highlight h in _allHighlights)
		{
			if (h.Parent == parent && h.Enabled && !h.IsDeleted && !h.IsHidden)
			{
				return h;
			}
		}

		return null;
	}

	/// <summary>
	/// Get the highlight that applies to each parent. It covers the parent and its descendants, up to the next one with its own
	/// </summary>
	internal static Dictionary<Instance, Highlight> GetActiveHighlights(IEnumerable<Highlight> highlights)
	{
		Dictionary<Instance, Highlight> activeHighlights = [];
		foreach (Highlight highlight in highlights)
		{
			if (highlight.Parent is Instance parent && !activeHighlights.ContainsKey(parent) && FindActiveHighlight(parent) is Highlight active)
			{
				activeHighlights[parent] = active;
			}
		}
		return activeHighlights;
	}

	internal static void NotifyHierarchyChanged()
	{
		_hierarchyRefreshScheduled = false;

		if (_allHighlights.Count == 0 || Globals.IsHeadless || !Globals.UseNodes)
		{
			return;
		}

		List<Highlight> highlights = [.. _allHighlights];
		highlights.Sort((a, b) =>
		{
			int depthA = GetHierarchyDepth(a.Parent);
			int depthB = GetHierarchyDepth(b.Parent);
			int cmp = depthB.CompareTo(depthA);
			return cmp != 0 ? cmp : string.CompareOrdinal(a.ObjectID, b.ObjectID);
		});

		Dictionary<Instance, Highlight> activeHighlights = GetActiveHighlights(highlights);

		foreach (Highlight highlight in highlights)
		{
			if (!highlight.IsDeleted)
			{
				highlight.RefreshTargets(activeHighlights);
			}
		}
	}

	public static int GetHierarchyDepth(Instance? instance)
	{
		int depth = 0;
		Instance? cur = instance;
		while (cur != null)
		{
			depth++;
			cur = cur.Parent;
		}
		return depth;
	}

	private Color _outlineColor = new(1, 1, 1, 1);
	private Color _fillColor = new(1, 1, 1, 0.5f);

	private float _outlineSize = 2.0f;
	private bool _alwaysOnTop = false;
	private bool _enabled = true;
	private bool _ignoreTransparent = false;
	private bool _cameraInside = false;

	private readonly Dictionary<Instance, int> _transparencyWatched = [];

	private const float TransparentAlphaThreshold = 0.001f;

	// In the space of the mesh, so it needs to be large enough for meshes that are scaled down
	private const float OverlayCullMargin = 100.0f;

	private ShaderMaterial? _fillMaterialPart;
	private ShaderMaterial? _maskMaterialPart;
	private ShaderMaterial? _outlineMaterialPart;

	private ShaderMaterial? _fillMaterialMesh;
	private ShaderMaterial? _maskMaterialMesh;
	private ShaderMaterial? _outlineMaterialMesh;
	private Material? _activeMaterialMesh;

	private Instance? _currentTarget;
	private readonly HashSet<MeshInstance3D> _trackedMeshes = [];
	private readonly Dictionary<Instance, List<MeshInstance3D>> _trackedEntityMeshes = [];
	private readonly Dictionary<Part, PartProxy> _partProxies = [];
	private readonly Dictionary<Mesh, Action> _meshLoadedHandlers = [];

	private sealed class PartProxy(Highlight highlight, Part part, MeshInstance3D fillProxy, MeshInstance3D outlineProxy)
	{
		public MeshInstance3D FillProxy { get; } = fillProxy;
		public MeshInstance3D OutlineProxy { get; } = outlineProxy;

		public void UpdateMeshes()
		{
			if (!part.IsDeleted && Node.IsInstanceValid(FillProxy) && Node.IsInstanceValid(OutlineProxy))
			{
				highlight.UpdatePartProxyMeshes(part, this);
			}
		}
	}

	[Editable, ScriptProperty]
	public Color OutlineColor
	{
		get => _outlineColor;
		set
		{
			if (_outlineColor == value) return;
			_outlineColor = value;
			UpdateMaterials();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public Color FillColor
	{
		get => _fillColor;
		set
		{
			if (_fillColor == value) return;
			_fillColor = value;
			UpdateMaterials();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue(2.0f)]
	public float OutlineSize
	{
		get => _outlineSize;
		set
		{
			value = Mathf.Clamp(value, 0.0f, 15.0f);
			if (Mathf.IsEqualApprox(_outlineSize, value)) return;
			_outlineSize = value;
			UpdateAllPartProxies();
			UpdateMaterials();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue(false)]
	public bool AlwaysOnTop
	{
		get => _alwaysOnTop;
		set
		{
			if (_alwaysOnTop == value) return;
			_alwaysOnTop = value;
			UpdateAllPartProxies();
			UpdateMaterials();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue(true)]
	public bool Enabled
	{
		get => _enabled;
		set
		{
			if (_enabled == value) return;
			_enabled = value;
			UpdateMaterials();
			ScheduleHierarchyRefresh();
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue(false)]
	public bool IgnoreTransparent
	{
		get => _ignoreTransparent;
		set
		{
			if (_ignoreTransparent == value) return;
			_ignoreTransparent = value;
			if (!value)
			{
				ClearTransparencyWatches();
			}
			ScheduleHierarchyRefresh();
			OnPropertyChanged();
		}
	}

	public override void EnterTree()
	{
		base.EnterTree();
		_allHighlights.Add(this);

		if (Root != null)
		{
			Root.InstanceEnteredTree += OnWorldInstanceEnteredTree;
			Root.InstanceExitingTree += OnWorldInstanceExitingTree;
		}

		SetProcess(true);
		ScheduleHierarchyRefresh();
	}

	public override void ExitTree()
	{
		SetProcess(false);
		_allHighlights.Remove(this);

		if (Root != null)
		{
			Root.InstanceEnteredTree -= OnWorldInstanceEnteredTree;
			Root.InstanceExitingTree -= OnWorldInstanceExitingTree;
		}

		ClearTargetBindings();
		ScheduleHierarchyRefresh();
		base.ExitTree();
	}

	public override void PostReparent()
	{
		base.PostReparent();
		if (Parent != null && !IsDeleted)
		{
			_allHighlights.Add(this);
		}
		else
		{
			_allHighlights.Remove(this);
			ClearTargetBindings();
		}
		ScheduleHierarchyRefresh();
	}

	public override void PreDelete()
	{
		SetProcess(false);
		_allHighlights.Remove(this);

		if (Root != null)
		{
			Root.InstanceEnteredTree -= OnWorldInstanceEnteredTree;
			Root.InstanceExitingTree -= OnWorldInstanceExitingTree;
		}

		ClearTargetBindings();
		DisposeMaterials();
		ScheduleHierarchyRefresh();
		base.PreDelete();
	}

	public override void Process(double delta)
	{
		base.Process(delta);
		if (Globals.IsHeadless || !Globals.UseNodes) return;
		UpdateCameraInsideCheck();
	}

	private void UpdateCameraInsideCheck()
	{
		if (_currentTarget == null || _currentTarget.IsDeleted || !IsOutlineVisible) return;

		Camera3D? camera = _partProxies.Count > 0 ? GDNode?.GetViewport()?.GetCamera3D() : null;
		bool inside = camera != null && IsCameraInsideTarget(camera.GlobalPosition);

		if (inside != _cameraInside)
		{
			_cameraInside = inside;
			UpdateMaterials();
		}
	}

	private bool IsCameraInsideTarget(Vector3 camPos)
	{
		if (_currentTarget is Part part && !part.IsDeleted && Node.IsInstanceValid(part.GDNode3D))
		{
			if (_partProxies.ContainsKey(part))
				return IsPointInsidePart(part, camPos);
		}
		else
		{
			foreach (Part p in _partProxies.Keys)
			{
				if (!p.IsDeleted && Node.IsInstanceValid(p.GDNode3D) && IsPointInsidePart(p, camPos)) return true;
			}
		}
		return false;
	}

	private static bool IsPointInsidePart(Part part, Vector3 worldPos)
	{
		Vector3 localPos = part.GDNode3D.ToLocal(worldPos);
		Vector3 half = part.NodeSize * 0.5f;
		return Math.Abs(localPos.X) < half.X &&
			   Math.Abs(localPos.Y) < half.Y &&
			   Math.Abs(localPos.Z) < half.Z;
	}

	public override void HiddenChanged(bool to)
	{
		base.HiddenChanged(to);
		UpdateMaterials();
		ScheduleHierarchyRefresh();
	}

	private void RefreshTargets(Dictionary<Instance, Highlight> activeHighlights)
	{
		_currentTarget = Parent;

		if (_currentTarget == null || _currentTarget.IsDeleted || !_enabled || IsHidden)
		{
			ClearTargetBindings();
			UpdateMaterials();
			return;
		}

		if (Globals.IsHeadless || !Globals.UseNodes)
		{
			return;
		}

		ClearTransparencyWatches();

		HashSet<Instance> validTargets = GetValidTargets(activeHighlights);

		List<Part> partsToRemove = [];
		foreach (Part part in _partProxies.Keys)
		{
			if (!validTargets.Contains(part))
			{
				partsToRemove.Add(part);
			}
		}
		foreach (Part part in partsToRemove)
		{
			RemovePartTarget(part);
		}

		List<Instance> entitiesToRemove = [];
		foreach (Instance ent in _trackedEntityMeshes.Keys)
		{
			if (!validTargets.Contains(ent))
			{
				entitiesToRemove.Add(ent);
			}
		}
		foreach (Instance ent in entitiesToRemove)
		{
			RemoveTargetInstance(ent);
		}

		foreach (Instance target in validTargets)
		{
			AddTargetInstance(target);
		}

		UpdateMaterials();
	}

	internal HashSet<Instance> GetValidTargets(Dictionary<Instance, Highlight> activeHighlights)
	{
		HashSet<Instance> targets = [];
		if (Parent is Instance parent && activeHighlights.GetValueOrDefault(parent) == this)
		{
			CollectValidTargets(parent, activeHighlights, targets);
		}
		return targets;
	}

	private void CollectValidTargets(Instance root, Dictionary<Instance, Highlight> activeHighlights, HashSet<Instance> result)
	{
		if (root.IsDeleted) return;

		if (root is not Highlight && !IsExcludedFromHighlight(root))
		{
			bool skip = false;
			if (_ignoreTransparent && (root is Entity || root is PolytorianModel))
			{
				int state = GetTransparencyState(root);
				WatchTransparency(root, state);
				skip = root is Entity && state != 0;
			}

			if (!skip)
			{
				result.Add(root);
			}
		}

		foreach (Instance child in root.Children)
		{
			// Another highlight takes over from here
			if (activeHighlights.ContainsKey(child)) continue;

			CollectValidTargets(child, activeHighlights, result);
		}
	}

	private static bool IsExcludedFromHighlight(Instance instance) =>
		instance is Image3D
			or GUI3D
			or Marker3D;

	private static int GetTransparencyState(Instance instance)
	{
		static bool Clear(Color c) => c.A < TransparentAlphaThreshold;

		return instance switch
		{
			Entity entity => Clear(entity.Color) ? 1 : 0,
			PolytorianModel pm =>
				(Clear(pm.HeadColor) ? 1 << 0 : 0) |
				(Clear(pm.TorsoColor) ? 1 << 1 : 0) |
				(Clear(pm.LeftArmColor) ? 1 << 2 : 0) |
				(Clear(pm.RightArmColor) ? 1 << 3 : 0) |
				(Clear(pm.LeftLegColor) ? 1 << 4 : 0) |
				(Clear(pm.RightLegColor) ? 1 << 5 : 0),
			_ => 0,
		};
	}

	private static bool IsTransparentLimb(PolytorianModel pm, MeshInstance3D m3d)
	{
		int state = GetTransparencyState(pm);
		if (state == 0) return false;

		return (m3d == pm.HeadMeshInstance && (state & (1 << 0)) != 0)
			|| (m3d == pm.TorsoMeshInstance && (state & (1 << 1)) != 0)
			|| (m3d == pm.LeftArmMeshInstance && (state & (1 << 2)) != 0)
			|| (m3d == pm.RightArmMeshInstance && (state & (1 << 3)) != 0)
			|| (m3d == pm.LeftLegMeshInstance && (state & (1 << 4)) != 0)
			|| (m3d == pm.RightLegMeshInstance && (state & (1 << 5)) != 0);
	}

	private void WatchTransparency(Instance instance, int state)
	{
		if (_transparencyWatched.ContainsKey(instance)) return;
		_transparencyWatched[instance] = state;
		instance.PropertyChanged.Connect<string>(OnWatchedPropertyChanged);
	}

	private void ClearTransparencyWatches()
	{
		foreach (Instance instance in _transparencyWatched.Keys)
		{
			if (!instance.IsDeleted)
			{
				instance.PropertyChanged.Disconnect<string>(OnWatchedPropertyChanged);
			}
		}
		_transparencyWatched.Clear();
	}

	private void OnWatchedPropertyChanged(string propertyName)
	{
		if (!_ignoreTransparent || !propertyName.EndsWith("Color", StringComparison.Ordinal)) return;

		bool changed = false;
		foreach (Instance instance in new List<Instance>(_transparencyWatched.Keys))
		{
			if (instance.IsDeleted) continue;
			int state = GetTransparencyState(instance);
			if (state != _transparencyWatched[instance])
			{
				_transparencyWatched[instance] = state;
				changed = true;
			}
		}

		if (changed)
		{
			ScheduleHierarchyRefresh();
		}
	}

	private void ClearTargetBindings()
	{
		ClearTransparencyWatches();

		foreach ((Mesh mesh, Action handler) in _meshLoadedHandlers)
		{
			if (!mesh.IsDeleted)
			{
				mesh.Loaded.Disconnect(handler);
			}
		}

		foreach (var (_, list) in _trackedEntityMeshes)
		{
			foreach (MeshInstance3D m3d in list)
			{
				if (Node.IsInstanceValid(m3d))
				{
					ClearOverlay(m3d);
				}
			}
		}
		_trackedEntityMeshes.Clear();
		_trackedMeshes.Clear();
		_meshLoadedHandlers.Clear();

		foreach ((Part part, PartProxy proxies) in _partProxies)
		{
			if (!part.IsDeleted)
			{
				part.ShapeChanged -= proxies.UpdateMeshes;
			}
			if (Node.IsInstanceValid(proxies.FillProxy))
			{
				proxies.FillProxy.MaterialOverride = null;
				proxies.FillProxy.MaterialOverlay = null;
				proxies.FillProxy.GetParent()?.RemoveChild(proxies.FillProxy);
				proxies.FillProxy.QueueFree();
			}
			if (Node.IsInstanceValid(proxies.OutlineProxy))
			{
				proxies.OutlineProxy.MaterialOverride = null;
				proxies.OutlineProxy.MaterialOverlay = null;
				proxies.OutlineProxy.GetParent()?.RemoveChild(proxies.OutlineProxy);
				proxies.OutlineProxy.QueueFree();
			}
		}
		_partProxies.Clear();

		_currentTarget = null;
	}

	private void AddTargetInstance(Instance instance)
	{
		if (instance.IsDeleted) return;

		if (instance is Part part)
		{
			AddPartTarget(part);
		}
		else if (instance is Mesh mesh)
		{
			AddMeshTarget(mesh);
		}
		else if (instance is not Model && instance.GDNode != null)
		{
			AddEntityMeshTarget(instance);
		}
	}

	private void RemoveTargetInstance(Instance instance)
	{
		if (instance is Part part)
		{
			RemovePartTarget(part);
		}
		else if (instance is Mesh mesh)
		{
			RemoveMeshTarget(mesh);
		}
		else if (instance is not Model)
		{
			RemoveEntityMeshTarget(instance);
		}
	}

	private void AddPartTarget(Part part)
	{
		if (_partProxies.ContainsKey(part)) return;
		if (Globals.IsHeadless || !Globals.UseNodes) return;
		if (!Node.IsInstanceValid(part.GDNode3D)) return;

		MeshInstance3D fillProxy = new()
		{
			Name = "HighlightFillProxy",
			CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
			Visible = false
		};
		fillProxy.SetMeta("HighlightProxy", true);

		MeshInstance3D outlineProxy = new()
		{
			Name = "HighlightOutlineProxy",
			CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
			Visible = false
		};
		outlineProxy.SetMeta("HighlightProxy", true);

		PartProxy proxies = new(this, part, fillProxy, outlineProxy);
		UpdatePartProxyMeshes(part, proxies);

		part.GDNode3D.AddChild(fillProxy, @internal: Node.InternalMode.Back);
		part.GDNode3D.AddChild(outlineProxy, @internal: Node.InternalMode.Back);

		part.ShapeChanged += proxies.UpdateMeshes;
		_partProxies[part] = proxies;

		ApplyPartProxyMaterials(proxies);
	}

	private void RemovePartTarget(Part part)
	{
		if (!_partProxies.Remove(part, out PartProxy? proxies)) return;

		part.ShapeChanged -= proxies.UpdateMeshes;
		if (Node.IsInstanceValid(proxies.FillProxy))
		{
			proxies.FillProxy.MaterialOverride = null;
			proxies.FillProxy.MaterialOverlay = null;
			proxies.FillProxy.GetParent()?.RemoveChild(proxies.FillProxy);
			proxies.FillProxy.QueueFree();
		}
		if (Node.IsInstanceValid(proxies.OutlineProxy))
		{
			proxies.OutlineProxy.MaterialOverride = null;
			proxies.OutlineProxy.MaterialOverlay = null;
			proxies.OutlineProxy.GetParent()?.RemoveChild(proxies.OutlineProxy);
			proxies.OutlineProxy.QueueFree();
		}
	}

	private void UpdateAllPartProxies()
	{
		foreach (PartProxy proxies in _partProxies.Values)
		{
			proxies.UpdateMeshes();
		}
	}

	private void UpdatePartProxyMeshes(Part part, PartProxy proxies)
	{
		float thickness = Math.Max(_outlineSize * 0.025f, 0.001f);

		Godot.Mesh shapeMesh = Globals.LoadShape(part.Shape.ToString()).Item1;

		proxies.FillProxy.Mesh = shapeMesh;
		proxies.FillProxy.Scale = part.NodeSize;

		proxies.OutlineProxy.Mesh = shapeMesh;
		proxies.OutlineProxy.Scale = part.NodeSize + Vector3.One * (thickness * 2.0f);
	}

	private void AddMeshTarget(Mesh mesh)
	{
		if (!_meshLoadedHandlers.ContainsKey(mesh))
		{
			Action handler = () => OnMeshAssetLoaded(mesh);
			_meshLoadedHandlers[mesh] = handler;
			mesh.Loaded.Connect(handler);
		}

		AddEntityMeshTarget(mesh);
	}

	private void RemoveMeshTarget(Mesh mesh)
	{
		if (_meshLoadedHandlers.Remove(mesh, out Action? handler))
		{
			mesh.Loaded.Disconnect(handler);
		}

		RemoveEntityMeshTarget(mesh);
	}

	private void AddEntityMeshTarget(Instance entity)
	{
		if (Globals.IsHeadless || !Globals.UseNodes) return;
		if (entity.GDNode == null || !Node.IsInstanceValid(entity.GDNode)) return;

		RemoveEntityMeshTarget(entity);

		List<MeshInstance3D> scanned = ScanMeshInstances(entity, entity.GDNode);
		_trackedEntityMeshes[entity] = scanned;
		foreach (MeshInstance3D m3d in scanned)
		{
			_trackedMeshes.Add(m3d);
			ApplyOverlay(m3d);
		}
	}

	private void RemoveEntityMeshTarget(Instance entity)
	{
		if (!_trackedEntityMeshes.Remove(entity, out List<MeshInstance3D>? list)) return;

		foreach (MeshInstance3D m3d in list)
		{
			_trackedMeshes.Remove(m3d);
			if (Node.IsInstanceValid(m3d))
			{
				ClearOverlay(m3d);
			}
		}
	}

	private void ApplyOverlay(MeshInstance3D m3d)
	{
		m3d.MaterialOverlay = _activeMaterialMesh;
		m3d.ExtraCullMargin = _activeMaterialMesh != null ? OverlayCullMargin : 0;
	}

	private void ClearOverlay(MeshInstance3D m3d)
	{
		Material? overlay = m3d.MaterialOverlay;

		// Another highlight may already use this mesh
		if (overlay != null &&
			overlay != _activeMaterialMesh &&
			overlay != _fillMaterialMesh &&
			overlay != _maskMaterialMesh &&
			overlay != _outlineMaterialMesh)
		{
			return;
		}

		m3d.MaterialOverlay = null;
		m3d.ExtraCullMargin = 0;
	}

	private void OnMeshAssetLoaded(Mesh mesh)
	{
		if (_currentTarget == null || _currentTarget.IsDeleted || mesh.IsDeleted) return;

		AddEntityMeshTarget(mesh);
	}

	private List<MeshInstance3D> ScanMeshInstances(Instance owner, Node rootNode)
	{
		List<MeshInstance3D> result = [];
		if (Globals.IsHeadless || !Globals.UseNodes) return result;
		if (!Node.IsInstanceValid(rootNode)) return result;

		void CheckNode(Node node)
		{
			if (node is MeshInstance3D m3d)
			{
				if (m3d.IsQueuedForDeletion()) return;
				if (m3d.HasMeta("HighlightProxy")) return;
				if (m3d.Name.ToString().Contains("Highlight", StringComparison.OrdinalIgnoreCase)) return;
				if (_ignoreTransparent && owner is PolytorianModel pm && IsTransparentLimb(pm, m3d)) return;

				Node? parent = m3d.GetParent();
				bool isPartOrProxy = false;
				while (parent != null && parent != rootNode)
				{
					if (parent.Name.ToString().Contains("Highlight", StringComparison.OrdinalIgnoreCase) || parent.HasMeta("HighlightProxy"))
					{
						isPartOrProxy = true;
						break;
					}
					parent = parent.GetParent();
				}
				if (!isPartOrProxy)
				{
					result.Add(m3d);
				}
			}
		}

		// Only collect meshes that belong to the owner itself. Stop at any node that is another
		// instance's GDNode: CollectValidTargets adds that child as its own target (or leaves it
		// out if excluded or owned by another Highlight). Without this, a VoiceBox/Image3D/etc.
		// under an NPC would still be highlighted through the NPC's scan.
		void Walk(Node node)
		{
			if (node != rootNode && GetNetObjFromProxy(node) is Instance other && other != owner)
			{
				return;
			}
			if (node.HasMeta("HighlightProxy"))
			{
				return;
			}

			CheckNode(node);

			foreach (Node child in node.GetChildren(true))
			{
				Walk(child);
			}
		}

		Walk(rootNode);
		return result;
	}

	private void OnWorldInstanceEnteredTree(Instance instance)
	{
		if (instance is Highlight)
		{
			ScheduleHierarchyRefresh();
		}
		else if (_currentTarget != null && !_currentTarget.IsDeleted && (instance.IsDescendantOf(_currentTarget) || instance == _currentTarget))
		{
			ScheduleHierarchyRefresh();
		}
	}

	private void OnWorldInstanceExitingTree(Instance instance)
	{
		if (instance is Highlight)
		{
			ScheduleHierarchyRefresh();
		}
		else if (instance == _currentTarget)
		{
			ClearTargetBindings();
		}
		else if (_currentTarget != null && !_currentTarget.IsDeleted && instance.IsDescendantOf(_currentTarget))
		{
			RemoveTargetInstance(instance);
			ScheduleHierarchyRefresh();
		}
	}

	private bool IsOutlineVisible => _outlineColor.A > 0.001f && _outlineSize > 0.0001f;

	private void UpdateMaterials()
	{
		if (Globals.IsHeadless || !Globals.UseNodes) return;

		bool hasFill = _enabled && !IsHidden && _currentTarget != null && _fillColor.A > 0.001f;
		bool hasOutline = _enabled && !IsHidden && !_cameraInside && _currentTarget != null && IsOutlineVisible;

		if (!hasFill && !hasOutline)
		{
			_activeMaterialMesh = null;
			ApplyActiveMaterials(false, false);
			return;
		}

		int depth = GetHierarchyDepth(_currentTarget);
		int clampedDepth = Math.Clamp(depth, 0, 20);
		int depthOffset = (20 - clampedDepth) * 2;
		int basePriority = (_alwaysOnTop ? 60 : 0) + depthOffset;
		Shader currentFillShader = _alwaysOnTop ? FillOnTopShader : FillShader;
		Shader currentOutlineShader = _alwaysOnTop ? OutlineOnTopShader : OutlineShader;
		float meshOutlineThickness = Math.Max(_outlineSize * 0.025f, 0.001f);

		// Part Materials
		if (hasFill)
		{
			_fillMaterialPart ??= new ShaderMaterial();
			_fillMaterialPart.Shader = currentFillShader;
			_fillMaterialPart.SetShaderParameter("fill_color", _fillColor);
			_fillMaterialPart.RenderPriority = basePriority + 1;
			_fillMaterialPart.NextPass = null;
		}
		else if (hasOutline)
		{
			_maskMaterialPart ??= new ShaderMaterial();
			_maskMaterialPart.Shader = currentFillShader;
			_maskMaterialPart.SetShaderParameter("fill_color", new Color(0, 0, 0, 0));
			_maskMaterialPart.RenderPriority = basePriority + 1;
			_maskMaterialPart.NextPass = null;
		}

		if (hasOutline)
		{
			_outlineMaterialPart ??= new ShaderMaterial();
			_outlineMaterialPart.Shader = currentOutlineShader;
			_outlineMaterialPart.SetShaderParameter("outline_color", _outlineColor);
			_outlineMaterialPart.SetShaderParameter("outline_size", 0.0f); // Pre-expanded in mesh
			_outlineMaterialPart.SetShaderParameter("camera_inside", _cameraInside);
			_outlineMaterialPart.RenderPriority = basePriority + 2;
			_outlineMaterialPart.NextPass = null;
		}

		if (hasOutline)
		{
			_outlineMaterialMesh ??= new ShaderMaterial();
			_outlineMaterialMesh.Shader = currentOutlineShader;
			_outlineMaterialMesh.SetShaderParameter("outline_color", _outlineColor);
			_outlineMaterialMesh.SetShaderParameter("outline_size", meshOutlineThickness);
			_outlineMaterialMesh.SetShaderParameter("camera_inside", _cameraInside);
			_outlineMaterialMesh.RenderPriority = basePriority + 2;
			_outlineMaterialMesh.NextPass = null;
		}

		if (hasFill)
		{
			_fillMaterialMesh ??= new ShaderMaterial();
			_fillMaterialMesh.Shader = currentFillShader;
			_fillMaterialMesh.SetShaderParameter("fill_color", _fillColor);
			_fillMaterialMesh.RenderPriority = basePriority + 1;
			_fillMaterialMesh.NextPass = hasOutline ? _outlineMaterialMesh : null;
			_activeMaterialMesh = _fillMaterialMesh;
		}
		else if (hasOutline)
		{
			_maskMaterialMesh ??= new ShaderMaterial();
			_maskMaterialMesh.Shader = currentFillShader;
			_maskMaterialMesh.SetShaderParameter("fill_color", new Color(0, 0, 0, 0));
			_maskMaterialMesh.RenderPriority = basePriority + 1;
			_maskMaterialMesh.NextPass = hasOutline ? _outlineMaterialMesh : null;
			_activeMaterialMesh = _maskMaterialMesh;
		}
		else
		{
			_activeMaterialMesh = null;
		}

		ApplyActiveMaterials(hasFill, hasOutline);
	}

	private void ApplyActiveMaterials(bool hasFill, bool hasOutline)
	{
		foreach (MeshInstance3D mesh in _trackedMeshes)
		{
			if (Node.IsInstanceValid(mesh))
			{
				ApplyOverlay(mesh);
			}
		}

		foreach ((_, PartProxy proxies) in _partProxies)
		{
			ApplyPartProxyMaterials(proxies);
		}
	}

	private void ApplyPartProxyMaterials(PartProxy proxies)
	{
		bool hasFill = _enabled && !IsHidden && _currentTarget != null && _fillColor.A > 0.001f;
		bool hasOutline = _enabled && !IsHidden && _currentTarget != null && IsOutlineVisible;

		if (Node.IsInstanceValid(proxies.FillProxy))
		{
			if (hasFill)
			{
				proxies.FillProxy.Visible = true;
				proxies.FillProxy.MaterialOverride = _fillMaterialPart;
			}
			else if (hasOutline)
			{
				proxies.FillProxy.Visible = true;
				proxies.FillProxy.MaterialOverride = _maskMaterialPart;
			}
			else
			{
				proxies.FillProxy.Visible = false;
				proxies.FillProxy.MaterialOverride = null;
			}
		}

		if (Node.IsInstanceValid(proxies.OutlineProxy))
		{
			bool needOutlineProxy = hasOutline;
			if (needOutlineProxy)
			{
				proxies.OutlineProxy.Visible = true;
				proxies.OutlineProxy.MaterialOverride = _outlineMaterialPart;
			}
			else
			{
				proxies.OutlineProxy.Visible = false;
				proxies.OutlineProxy.MaterialOverride = null;
			}
		}
	}

	private void DisposeMaterials()
	{
		_activeMaterialMesh = null;

		_fillMaterialPart?.Dispose();
		_fillMaterialPart = null;

		_maskMaterialPart?.Dispose();
		_maskMaterialPart = null;

		_outlineMaterialPart?.Dispose();
		_outlineMaterialPart = null;

		_fillMaterialMesh?.Dispose();
		_fillMaterialMesh = null;

		_maskMaterialMesh?.Dispose();
		_maskMaterialMesh = null;

		_outlineMaterialMesh?.Dispose();
		_outlineMaterialMesh = null;
	}
}
