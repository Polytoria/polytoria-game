// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Datamodel;
using System;
using System.Collections.Generic;

namespace Polytoria.Creator.UI;

public partial class PropertiesView : Control
{
	public VBoxContainer PropertiesContainer = null!;
	public InstanceTagView TagsView = null!;

	/// <summary>
	/// The instances the rows were made for
	/// </summary>
	public List<Instance> ShownInstances = [];
	public event Action? RefreshRequested;

	public void RefreshRows() => RefreshRequested?.Invoke();

	public override void _EnterTree()
	{
		PropertiesContainer = GetNode<VBoxContainer>("Properties/Margin/Container");
		TagsView = GetNode<InstanceTagView>("Tags");
		base._EnterTree();
	}
}
