// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;

namespace Polytoria.Shared.Misc;

/// <summary>
/// How a character of a given size appears to a camera, and how often it is worth animating
/// </summary>
public static class CharacterVisibility
{
	private const float CharacterHeight = 6;
	// Characters are scaled around their feet
	private const float FeetY = -3;

	private const double MediumInterval = 0.03;
	private const double FarInterval = 0.06;

	/// <summary>
	/// Box around the character in any pose, never smaller than the one of an unscaled character
	/// </summary>
	public static Aabb ScreenBounds(Vector3 size)
	{
		Vector3 scale = size.Abs().Max(Vector3.One);
		return new Aabb(
			new Vector3(-3 * scale.X, FeetY - 0.5f * scale.Y, -3 * scale.Z),
			new Vector3(6 * scale.X, 9 * scale.Y, 6 * scale.Z)
		);
	}

	/// <summary>
	/// Seconds between two animation steps that are not noticeable at this distance, 0 for every frame
	/// </summary>
	public static double UpdateInterval(Vector3 size, float distance, float verticalFovDegrees)
	{
		Vector3 scale = size.Abs();
		float height = CharacterHeight * Mathf.Max(scale.X, Mathf.Max(scale.Y, scale.Z));
		float visibleHeight = 2 * distance * Mathf.Tan(Mathf.DegToRad(verticalFovDegrees) / 2);

		if (height >= visibleHeight * 0.15f) return 0;
		return height >= visibleHeight * 0.05f ? MediumInterval : FarInterval;
	}
}
