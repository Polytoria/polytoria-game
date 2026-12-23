// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;

namespace Polytoria.Datamodel;

[Abstract]
public abstract partial class Entity : RigidBody
{
	internal const uint CameraClipCollisionLayerMask = 1u << 5;

	[Editable, ScriptProperty]
	public virtual Color Color
	{
		get;
		set
		{
			if (field == value)
			{
				return;
			}

			field = value;
			OnPropertyChanged();
		}
	} = new(1, 1, 1);

	[Editable, ScriptProperty, DefaultValue(true)]
	public virtual bool CastShadows
	{
		get;
		set
		{
			if (field == value)
			{
				return;
			}

			field = value;
			OnPropertyChanged();
		}
	} = true;

	[Editable, ScriptProperty, DefaultValue(false)]
	public bool IsSpawn
	{
		get;
		set
		{
			if (field == value)
			{
				return;
			}

			field = value;

			if (field)
			{
				Root.Environment.RegisterSpawnPoint(this);
			}
			else
			{
				Root.Environment.UnregisterSpawnPoint(this);
			}
		}
	} = false;

	public override void Init()
	{
		base.Init();
		UpdateCamLayer();
	}

	public override void PreDelete()
	{
		// Unregister spawnpoint on delete
		Root?.Environment?.UnregisterSpawnPoint(this);
		base.PreDelete();
	}

	internal void UpdateCamLayer()
	{
		ApplyCollisionObjectLayers();
	}

	protected override uint GetAppliedCollisionLayers()
	{
		uint layers = base.GetAppliedCollisionLayers();

		return Color.A > 0.5f
			? layers | CameraClipCollisionLayerMask
			: layers & ~CameraClipCollisionLayerMask;
	}
}
