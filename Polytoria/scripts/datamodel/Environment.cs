// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Scripting;
using Polytoria.Shared;
using Polytoria.Utils;
using System;
using System.Collections.Generic;

namespace Polytoria.Datamodel;

[Static("Environment")]
public sealed partial class Environment : Instance
{
	private const int MaxOverlaps = 2048;

	private static class HitKeys
	{
		public static readonly Variant Rid = "rid";
		public static readonly Variant Collider = "collider";
		public static readonly Variant ColliderId = "collider_id";
		public static readonly Variant Position = "position";
		public static readonly Variant Point = "point";
		public static readonly Variant Normal = "normal";
	}

	// Array of spawnpioints
	public List<Entity> SpawnPoints = [];

	private Vector3 _gravity = new(0, -85, 0);
	private Camera? _currentCamera;
	private Camera3D? _cameraOverride;
	private bool _navBaking = false;
	private readonly List<Node3D> _navTemps = [];

	// Physics queries never overlap, so all of them can share these
	private PhysicsRayQueryParameters3D? _rayQuery;
	private Godot.Collections.Array<Rid>? _excluded;

	internal Camera3D? CurrentGDCamera;

	[ScriptProperty]
	public Camera? CurrentCamera
	{
		get
		{
			if (_currentCamera != null && _currentCamera.IsDeleted)
			{
				_currentCamera = null;
			}
			return _currentCamera;
		}
		set
		{
			_currentCamera = value;
			EnforceCamera();
		}
	}

	internal Camera3D? CameraOverride
	{
		get => _cameraOverride;
		set
		{
			_cameraOverride = value;
			EnforceCamera();
		}
	}

	public int PartCount = 0;

	private float _partDestroyHeight;
	private bool _autoGenerateNavMesh;
	private Lighting.SkyboxEnum _skybox = Lighting.SkyboxEnum.Day1;
	private bool _fogEnabled = false;
	private Color _fogColor = new(1, 1, 1);
	private float _fogStartDistance = 0;
	private float _fogEndDistance = 250;

	private NavigationRegion3D _navRegion = null!;
	private NavigationMesh _navMesh = null!;

	[Editable, ScriptProperty]
	public Vector3 Gravity
	{
		get => _gravity;
		set
		{
			_gravity = value;

			Rid space = Root.World3D.Space;
			if (_gravity == Vector3.Zero)
			{
				PhysicsServer3D.AreaSetParam(space, PhysicsServer3D.AreaParameter.Gravity, 0);
			}
			else
			{
				float strength = _gravity.Length();
				PhysicsServer3D.AreaSetParam(space, PhysicsServer3D.AreaParameter.Gravity, strength / 5f);
				PhysicsServer3D.AreaSetParam(space, PhysicsServer3D.AreaParameter.GravityVector, _gravity / strength);
			}

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue(-2000f)]
	public float PartDestroyHeight
	{
		get => _partDestroyHeight;
		set
		{
			_partDestroyHeight = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue(false)]
	public bool AutoGenerateNavMesh
	{
		get => _autoGenerateNavMesh;
		set
		{
			_autoGenerateNavMesh = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, Attributes.Obsolete("Replaced with Lighting.Skybox")]
	public Lighting.SkyboxEnum Skybox
	{
		get => _skybox;
		set
		{
			_skybox = value;
			Lighting.Skybox = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, Attributes.Obsolete("Replaced with Lighting.FogEnabled")]
	public bool FogEnabled
	{
		get => _fogEnabled;
		set
		{
			_fogEnabled = value;
			Lighting.FogEnabled = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, Attributes.Obsolete("Replaced with Lighting.FogColor")]
	public Color FogColor
	{
		get => _fogColor;
		set
		{
			_fogColor = value;
			Lighting.FogColor = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, Attributes.Obsolete("Replaced with Lighting.FogStartDistance")]
	public float FogStartDistance
	{
		get => _fogStartDistance;
		set
		{
			_fogStartDistance = value;
			Lighting.FogStartDistance = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, Attributes.Obsolete("Replaced with Lighting.FogEndDistance")]
	public float FogEndDistance
	{
		get => _fogEndDistance;
		set
		{
			_fogEndDistance = value;
			Lighting.FogEndDistance = value;
			OnPropertyChanged();
		}
	}

	private Lighting Lighting
	{
		get
		{
			Lighting lighting = Root.Lighting;

			if (lighting == null)
			{
				lighting = Globals.LoadInstance<Lighting>(Root);
				lighting.Parent = Root;
			}

			return lighting;
		}
	}

	internal void EnforceCamera()
	{
		if (CameraOverride != null)
		{
			CameraOverride.MakeCurrent();
			CurrentGDCamera = CameraOverride;
		}
		else
		{
			CurrentCamera?.Camera3D?.MakeCurrent();
			CurrentGDCamera = CurrentCamera?.Camera3D;
		}
	}

	public override void Init()
	{
		_navRegion = new();
		GDNode.AddChild(_navRegion, false, Node.InternalMode.Front);
		_navRegion.BakeFinished += OnNavMeshBaked;
		if (Root.IsLoaded)
		{
			OnReady();
		}
		else
		{
			Root.Loaded.Once(OnReady);
		}
		base.Init();
	}

	public override void PreDelete()
	{
		_navRegion.BakeFinished -= OnNavMeshBaked;
		SpawnPoints.Clear();
		_navTemps.Clear();
		_rayQuery?.Dispose();
		_rayQuery = null;
		base.PreDelete();
	}

	private void OnReady()
	{
		if (AutoGenerateNavMesh)
		{
			RebuildNavMesh();
		}
	}

	private void OnNavMeshBaked()
	{
		foreach (var item in _navTemps)
		{
			item.QueueFree();
		}

		_navTemps.Clear();
		_navBaking = false;
	}


	public void RegisterSpawnPoint(Entity spawnpoint)
	{
		SpawnPoints.Add(spawnpoint);
	}

	public void UnregisterSpawnPoint(Entity spawnpoint)
	{
		SpawnPoints.Remove(spawnpoint);
	}

	private Godot.Collections.Dictionary IntersectRay(Vector3 from, Vector3 to, bool collideWithAreas, Godot.Collections.Array<Rid> excluded)
	{
		PhysicsRayQueryParameters3D query = _rayQuery ??= new();
		query.From = from;
		query.To = to;
		query.CollideWithAreas = collideWithAreas;
		query.Exclude = excluded;

		return Root.World3D.DirectSpaceState.IntersectRay(query);
	}

	private bool CastRay(Vector3 origin, Vector3 direction, float maxDistance, Godot.Collections.Array<Rid> excluded, out RayResult hit, out Rid collider)
	{
		direction = direction.Normalized();
		using Godot.Collections.Dictionary result = IntersectRay(origin, origin + direction * maxDistance, true, excluded);

		if (result.Count == 0)
		{
			hit = default;
			collider = default;
			return false;
		}

		Vector3 hitPos = result[HitKeys.Position].AsVector3();
		collider = result[HitKeys.Rid].AsRid();
		hit = new()
		{
			Origin = origin,
			Direction = direction,
			Position = hitPos,
			Normal = result[HitKeys.Normal].AsVector3(),
			Distance = (origin - hitPos).Length(),
			Instance = ColliderToInstance((Node)result[HitKeys.Collider].AsGodotObject())
		};
		return true;
	}

	/// <summary>
	/// Exclude a hit from further queries. A physical has a body and often a touch area too, but must only be hit once
	/// </summary>
	private static void ExcludeHit(Godot.Collections.Array<Rid> excluded, Rid collider, Instance? instance)
	{
		excluded.Add(collider);
		(instance as Physical)?.AddRids(excluded);
	}

	internal bool HasLineOfSight(Vector3 from, Vector3 to, Instance[] ignoreList)
	{
		Godot.Collections.Array<Rid> excluded = GetExcluded(ignoreList);
		using Godot.Collections.Dictionary result = IntersectRay(from, to, false, excluded);

		return result.Count == 0;
	}

	[ScriptMethod]
	public RayResult? Raycast(Vector3 origin, Vector3 direction, float maxDistance = 10000f, Instance[]? ignoreList = null, uint passthroughMask = 0)
	{
		Godot.Collections.Array<Rid> excluded = GetExcluded(ignoreList);

		while (CastRay(origin, direction, maxDistance, excluded, out RayResult hit, out Rid collider))
		{
			if (hit.Instance is not Physical p || (p.RayPassthrough & passthroughMask) == 0) return hit;
			ExcludeHit(excluded, collider, p);
		}

		return null;
	}

	[ScriptMethod]
	public RayResult[] RaycastAll(Vector3 origin, Vector3 direction, float maxDistance = 1000, Instance[]? ignoreList = null)
	{
		Godot.Collections.Array<Rid> excluded = GetExcluded(ignoreList);
		List<RayResult> rayResults = [];

		while (CastRay(origin, direction, maxDistance, excluded, out RayResult hit, out Rid collider))
		{
			rayResults.Add(hit);
			ExcludeHit(excluded, collider, hit.Instance);
		}

		return [.. rayResults];
	}

	[ScriptMethod]
	public RayResult[] RaycastGather(Vector3 origin, Vector3 direction, float maxDistance = 10000f, Instance[]? ignoreList = null, uint passthroughMask = 0)
	{
		Godot.Collections.Array<Rid> excluded = GetExcluded(ignoreList);
		List<RayResult> rayResults = [];

		while (CastRay(origin, direction, maxDistance, excluded, out RayResult hit, out Rid collider))
		{
			rayResults.Add(hit);
			if (hit.Instance is not Physical p || (p.RayPassthrough & passthroughMask) == 0) break;
			ExcludeHit(excluded, collider, p);
		}

		return [.. rayResults];
	}

	private static Instance? ColliderToInstance(Node collider)
	{
		Instance? instance = null;

		if (collider is Area3D a3d)
		{
			instance = Physical.GetPhysicalFromCollider(a3d);
		}

		if (collider is PhysicsBody3D r)
		{
			instance = (Instance?)GetNetObjFromProxy(r);
		}

		return instance;
	}

	[ScriptMethod]
	public Instance[] OverlapSphere(Vector3 origin, float radius, Instance[]? ignoreList = null)
	{
		using SphereShape3D shape = new() { Radius = radius / 2 };

		return PerformOverlap(ignoreList, shape, new(Basis.Identity, origin));
	}

	[ScriptMethod]
	public Instance[] OverlapBox(Vector3 pos, Vector3 size, Vector3 rot, Instance[]? ignoreList = null)
	{
		Transform3D t = new()
		{
			Origin = pos
		};
		Quaternion q = Quaternion.FromEuler(rot.FlipEuler());
		Basis basis = new(q);
		t.Basis = basis;
		t = t.Scaled(Vector3.One);

		using BoxShape3D shape = new() { Size = size };

		return PerformOverlap(ignoreList, shape, t);
	}

	private Instance[] PerformOverlap(Instance[]? ignoreList, Shape3D shape, Transform3D transform)
	{
		Godot.Collections.Array<Rid> excluded = GetExcluded(ignoreList);
		using PhysicsShapeQueryParameters3D query = new()
		{
			Shape = shape,
			Transform = transform,
			CollideWithAreas = true,
			CollideWithBodies = true,
			Exclude = excluded
		};

		Godot.Collections.Array<Godot.Collections.Dictionary> results = Root.World3D.DirectSpaceState.IntersectShape(query, MaxOverlaps);
		HashSet<Instance> intersects = [];

		foreach (Godot.Collections.Dictionary result in results)
		{
			Instance? i = ColliderToInstance((Node)result[HitKeys.Collider].AsGodotObject());
			result.Dispose();

			if (i != null)
			{
				intersects.Add(i);
			}
		}

		return [.. intersects];
	}

	[ScriptMethod]
	public RayResult[] Spherecast(Vector3 origin, float radius, Vector3 direction, float maxDistance = 1000f, Instance[]? ignoreList = null, int maxResults = 1)
	{
		using SphereShape3D shape = new() { Radius = radius };

		return PerformShapecast(shape, new(Basis.Identity, origin), direction, maxDistance, ignoreList, maxResults);
	}

	private RayResult[] PerformBoxcast(Vector3 size, Transform3D transform, Vector3 direction, float maxDistance, Instance[]? ignoreList, int maxResults)
	{
		using BoxShape3D shape = new() { Size = size };

		return PerformShapecast(shape, transform, direction, maxDistance, ignoreList, maxResults);
	}

	[ScriptMethod]
	public RayResult[] Boxcast(Vector3 origin, Vector3 size, Vector3 rot, Vector3 direction, float maxDistance = 1000f, Instance[]? ignoreList = null, int maxResults = 1)
	{
		return PerformBoxcast(size, new(Basis.FromEuler(rot.DegToRad()), origin), direction, maxDistance, ignoreList, maxResults);
	}

	[ScriptMethod]
	public RayResult[] Boxcast(Vector3 origin, Vector3 size, Quaternion q, Vector3 direction, float maxDistance = 1000f, Instance[]? ignoreList = null, int maxResults = 1)
	{
		return PerformBoxcast(size, new(new(q), origin), direction, maxDistance, ignoreList, maxResults);
	}

	private RayResult[] PerformShapecast(Resource shape, Transform3D transform, Vector3 direction, float maxDistance, Instance[]? ignoreList, int maxResults)
	{
		PhysicsDirectSpaceState3D spaceState = Root.World3D.DirectSpaceState;
		Godot.Collections.Array<Rid> excluded = GetExcluded(ignoreList);

		Vector3 motion = direction.Normalized() * maxDistance;

		using PhysicsShapeQueryParameters3D query = new()
		{
			Shape = shape,
			Motion = motion,
			CollideWithAreas = true,
			CollideWithBodies = true,
		};

		List<RayResult> results = new(maxResults);

		while (results.Count < maxResults)
		{
			query.Transform = transform;
			query.Exclude = excluded;

			// where do we hit?
			float[] fractions = spaceState.CastMotion(query);
			float collisionFraction = fractions[1];
			if (collisionFraction == 1f) break; // moved all of the way, no collision

			// what do we hit?
			query.Transform = transform.Translated(motion * (collisionFraction + 1e-5f));
			using Godot.Collections.Dictionary result = spaceState.GetRestInfo(query);
			if (result.Count == 0) break;

			// GetRestInfo doesn't provide the collider, grab it manually
			Node collider = (Node)GodotObject.InstanceFromId(result[HitKeys.ColliderId].AsUInt64())!;
			Instance? instance = ColliderToInstance(collider);
			ExcludeHit(excluded, result[HitKeys.Rid].AsRid(), instance);

			Vector3 hitPos = result[HitKeys.Point].AsVector3();
			Vector3 normal = result[HitKeys.Normal].AsVector3();
			results.Add(new()
			{
				Origin = transform.Origin,
				Direction = direction.Normalized(),
				Position = hitPos,
				Normal = normal,
				Distance = maxDistance * collisionFraction,
				Instance = instance,
			});
		}

		return [.. results];
	}

	[ScriptMethod, Attributes.Obsolete("Explosion can be created using Instance.New('Explosion')")]
	public void CreateExplosion(Vector3 position, float radius = 10f, float force = 5000f, bool affectAnchored = true, PTCallback? callback = null, float damage = 10000f)
	{
		Explosion explod = New<Explosion>();
		explod.Position = position;
		explod.Radius = radius;
		explod.Force = force;
		explod.AffectAnchored = affectAnchored;
		explod.Damage = damage;
		if (callback != null)
		{
			explod.Touched.Connect((Instance hitted) =>
			{
				callback.Invoke(hitted);
			});
		}
		explod.Parent = Root.Environment;
	}

	[ScriptMethod]
	public void RebuildNavMesh()
	{
		if (_navBaking) return;
		_navBaking = true;
		_navMesh = new()
		{
			AgentRadius = 2.25f,
			AgentHeight = 6,
			AgentMaxSlope = 70,
			CellSize = 0.75f,
			CellHeight = 1,
			AgentMaxClimb = 1.5f
		};

		_navTemps.Clear();

		// Build navigation mesh
		foreach (Instance i in GetDescendants())
		{
			if (i is Part part && part.CanCollide is true)
			{
				StaticBody3D staticBody = new();
				_navRegion.AddChild(staticBody);
				_navTemps.Add(staticBody);

				CollisionShape3D collisionShape = new()
				{
					Shape = part.ColliderShape
				};
				staticBody.AddChild(collisionShape);
				collisionShape.GlobalTransform = part.GetGlobalTransform();

			}
			else if (i is Mesh m && m.CanCollide is true)
			{
				Node3D md = (Node3D)m.GDNode.Duplicate();
				_navRegion.AddChild(md);
				_navTemps.Add(md);
			}
		}
		_navRegion.NavigationMesh = _navMesh;
		_navRegion.BakeNavigationMesh();
	}

	[ScriptMethod]
	public Vector3 GetPointOnNavMesh(Vector3 toPoint)
	{
		return NavigationServer3D.MapGetClosestPoint(Root.World3D.NavigationMap, toPoint);
	}

	private Godot.Collections.Array<Rid> GetExcluded(Instance[]? ignoreList)
	{
		_excluded ??= [];
		_excluded.Clear();
		foreach (Instance instance in ignoreList ?? [])
		{
			AddRidsOfTree(instance, _excluded);
		}
		return _excluded;
	}

	private static void AddRidsOfTree(Instance instance, Godot.Collections.Array<Rid> rids)
	{
		(instance as Physical)?.AddRids(rids);

#if CREATOR
		if (instance is Dynamic { HasBound: true } dyn)
		{
			rids.Add(dyn.GetBoundRid());
		}
#endif

		foreach (Instance child in instance.Children)
		{
			AddRidsOfTree(child, rids);
		}
	}

	public struct RayResult : IScriptObject
	{
		[ScriptProperty] public Vector3 Origin { get; set; }
		[ScriptProperty] public Vector3 Direction { get; set; }
		[ScriptProperty] public Vector3 Position { get; set; }
		[ScriptProperty] public Vector3 Normal { get; set; }
		[ScriptProperty] public float Distance { get; set; }
		[ScriptProperty] public Instance? Instance { get; set; }

		public override readonly int GetHashCode()
		{
			return HashCode.Combine(Origin, Direction, Position, Normal);
		}
	}
}
