// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Datamodel;
using Polytoria.Datamodel.Resources;
using Polytoria.Shared;
using System;
using System.Reflection;

namespace Polytoria.Tests;

public class AssetLinkTest : WorldTest
{

	[Fact]
	public void RepeatedSwaps_KeepNoHandlersOnOwner()
	{
		Part owner = World.New<Part>();
		int handlers = DeletedHandlerCount(owner);
		TestAsset asset = new();

		for (int i = 0; i < 100; i++)
		{
			asset.LinkTo(owner);
			asset.UnlinkFrom(owner);
		}

		Assert.Equal(handlers, DeletedHandlerCount(owner));
		Assert.Equal(0, asset.LinkCount);
		Assert.Empty(asset.LinkedTo);
	}

	[Fact]
	public void AssetUsedByTwoProperties_StaysLinkedUntilBothChange()
	{
		Part owner = World.New<Part>();
		TestAsset asset = new();
		TestAsset? first = null;
		TestAsset? second = null;

		BaseAsset.Assign(ref first, asset, owner);
		BaseAsset.Assign(ref second, asset, owner);
		Assert.Equal(1, asset.LinkCount);

		BaseAsset.Assign(ref first, null, owner);
		Assert.Equal(1, asset.LinkCount);
		Assert.False(asset.PendingDeletion);

		BaseAsset.Assign(ref second, null, owner);
		Assert.Equal(0, asset.LinkCount);
		Assert.True(asset.PendingDeletion);
	}

	[Fact]
	public void DeletingOwner_ReleasesAllItsUses()
	{
		Part owner = World.New<Part>();
		Part other = World.New<Part>();
		TestAsset asset = new();
		asset.LinkTo(owner);
		asset.LinkTo(owner);
		asset.LinkTo(other);
		Assert.Equal(2, asset.LinkCount);

		owner.Delete();
		Assert.Same(other, Assert.Single(asset.LinkedTo));
		Assert.Equal(1, asset.LinkCount);

		other.Delete();
		Assert.Equal(0, asset.LinkCount);
		Assert.True(asset.PendingDeletion);
	}

	[Fact]
	public void UnlinkingUnknownOwner_DoesNothing()
	{
		Part owner = World.New<Part>();
		TestAsset asset = new();
		asset.LinkTo(owner);

		asset.UnlinkFrom(World.New<Part>());

		Assert.Equal(1, asset.LinkCount);
		Assert.False(asset.PendingDeletion);
	}

	[Fact]
	public void AssigningSameAssetAgain_HandlesLoadOnce()
	{
		Part owner = World.New<Part>();
		TestAsset asset = new();
		TestAsset? field = null;
		int loads = 0;
		void onLoaded(Resource _) => loads++;

		ResourceAsset.Assign(ref field, asset, owner, onLoaded);
		ResourceAsset.Assign(ref field, asset, owner, onLoaded);
		asset.FinishLoad();
		Assert.Equal(1, loads);

		ResourceAsset.Assign(ref field, null, owner, onLoaded);
		asset.FinishLoad();
		Assert.Equal(1, loads);
		Assert.Null(field);
		Assert.Equal(0, asset.LinkCount);
	}

	[Fact]
	public void ReplacedAsset_NoLongerReachesOwner()
	{
		Part owner = World.New<Part>();
		TestAsset slow = new();
		TestAsset next = new();
		TestAsset? field = null;
		int loads = 0;
		void onLoaded(Resource _) => loads++;

		ResourceAsset.Assign(ref field, slow, owner, onLoaded);
		ResourceAsset.Assign(ref field, next, owner, onLoaded);
		slow.FinishLoad();
		Assert.Equal(0, loads);

		next.FinishLoad();
		Assert.Equal(1, loads);
		Assert.Same(next, field);
	}

	private static int DeletedHandlerCount(NetworkedObject obj)
	{
		FieldInfo field = typeof(NetworkedObject).GetField(nameof(NetworkedObject.Deleted), BindingFlags.Instance | BindingFlags.NonPublic)!;
		return ((Delegate?)field.GetValue(obj))?.GetInvocationList().Length ?? 0;
	}

	private sealed class TestAsset : ImageAsset
	{
		public void FinishLoad() => InvokeResourceLoaded(null!);
	}
}
