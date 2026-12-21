// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;

namespace Polytoria.Datamodel.Creator;

internal readonly record struct UIFieldState(Vector2 PositionOffset, Vector2 PositionRelative, Vector2 SizeOffset, Vector2 SizeRelative)
{
	public static UIFieldState Capture(UIField field) =>
		new(field.PositionOffset, field.PositionRelative, field.SizeOffset, field.SizeRelative);

	public void ApplyTo(UIField field)
	{
		field.PositionOffset = PositionOffset;
		field.PositionRelative = PositionRelative;
		field.SizeOffset = SizeOffset;
		field.SizeRelative = SizeRelative;
	}
}

internal sealed class UIFieldStateCommand(string title, UIField target, UIFieldState before, UIFieldState after) : CommandBase
{
	public override string Title => title;

	protected override void OnApply()
	{
		if (!target.IsDeleted) after.ApplyTo(target);
	}

	protected override void OnRevert()
	{
		if (!target.IsDeleted) before.ApplyTo(target);
	}
}
