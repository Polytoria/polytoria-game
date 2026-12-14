// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Datamodel;
using System;

namespace Polytoria.Client;

// Debug benchmark checks live in this partial class to keep the bridge internals private.
public partial class DatamodelBridge
{
	internal void CheckRenderedPart(Part part)
	{
		if (!_handles.TryGetValue(part, out var handle))
		{
			if (IsPartEligible(part)) throw new InvalidOperationException("Missing visible part");
			return;
		}

		MultiMesh mesh = handle.Batch.MultiMesh;
		if (!IsPartEligible(part) || !handle.Key.Equals(GetKeyForPart(part, part.Position, part.GDNode3D.GetWorld3D().Scenario, IsPartAttached(part))) ||
			handle.Index >= mesh.VisibleInstanceCount || handle.Batch.Parts[handle.Index] != part ||
			!mesh.GetInstanceTransform(handle.Index).IsEqualApprox(part.GetGlobalTransform()))
		{
			throw new InvalidOperationException($"Incorrect MultiMesh slot for {part.Name}");
		}

		Color expected = GetInstanceColor(part);
		Color rendered = mesh.GetInstanceColor(handle.Index);
		if (!rendered.IsEqualApprox(expected))
			throw new InvalidOperationException($"Incorrect MultiMesh color for {part.Name}, expected {expected}, got {rendered}");
	}

	internal void RebuildBenchmarkOccluders()
	{
		if (!_useOccluders || _partOccluders.Count < 1024) throw new InvalidOperationException("Expected 1024 occluders");
		foreach (OccluderChunk chunk in _occluderChunks.Values)
		{
			if (chunk.Parts.Count != 0) RebuildOccluder(chunk);
		}
	}
}
