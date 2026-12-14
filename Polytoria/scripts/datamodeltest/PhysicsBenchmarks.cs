// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Scripting;
using Polytoria.Shared;
using System;
using static Polytoria.DatamodelTest.PerformanceBenchmarks;

namespace Polytoria.Datamodel;

public partial class Physical
{
	internal static void CheckPositionSource(World world)
	{
		Part body = world.New<Part>(world.Environment);
		body.Anchored = true;
		body.Position = new Vector3(3, 5, 7);
		Check(body.IsFrozen && body.Position == body.GDNode3D.GlobalPosition);

		// Simulate a physics step that has not propagated back to the scene node yet.
		body.Anchored = false;
		body.ApplyFreeze(false);
		Transform3D simulated = body.GDNode3D.GlobalTransform.Translated(Vector3.Up);
		PhysicsServer3D.BodySetState(body.GDRigidBody.GetRid(), PhysicsServer3D.BodyState.Transform, simulated);
		Check(!body.IsFrozen && body.Position == simulated.Origin);
		body.Delete();
	}

	// Exercise contact accounting directly, without depending on physics engine frame timing.
	internal static void BenchmarkContacts(World world)
	{
		Physical sensor = Globals.LoadInstance<Part>(world);
		PTSignal<Physical> touched = sensor.Touched;
		sensor.SetNetworkParent(world.Environment);
		Check(ReferenceEquals(touched, sensor.Touched) && sensor.PhysicalArea == null);
		Part[] others = new Part[33];
		for (int i = 0; i < others.Length; i++) others[i] = world.New<Part>(world.Environment);

		int entered = 0, exited = 0, iterations = 0;
		void Enter(Physical hit) => entered++;
		void Exit(Physical hit) => exited++;
		touched.Connect<Physical>(Enter);
		Check(sensor._canTouch && sensor.PhysicalArea != null);
		sensor.TouchEnded.Connect<Physical>(Exit);
		Check(sensor._touchedListenerCount == 2);
		Measure("physics.contact", 50000, () =>
		{
			iterations++;
			// Two collider pairs on the same objects should fire each event only once.
			sensor.InternalInvokeTouched(others[0]);
			sensor.InternalInvokeTouched(others[0]);
			sensor.InternalInvokeTouchEnded(others[0], true);
			sensor.InternalInvokeTouchEnded(others[0], true);
		});
		Check(entered == iterations && entered == exited);
		for (int i = 0; i < 32; i++) sensor.InternalInvokeTouched(others[i]);
		Measure("physics.touching", 10000, () => Check(sensor.GetTouching().Length == 32));
		others[0].Delete();
		Check(sensor.GetTouching().Length == 31);
		sensor.InternalInvokeTouched(others[32]);
		Check(sensor.GetTouching().Length == 32);
		touched.Disconnect<Physical>(Enter);
		Check(sensor._canTouch);
		sensor.TouchEnded.Disconnect<Physical>(Exit);
		Check(!sensor._canTouch);
		sensor.Clicked.Connect<Player>(static _ => { });
		Check(sensor.NetEnsureTouchArea && sensor._canTouch);
		sensor.Delete();
		Check(!touched.HasConnections && !sensor.Clicked.HasConnections);
		for (int i = 1; i < others.Length; i++) others[i].Delete();
	}
}
