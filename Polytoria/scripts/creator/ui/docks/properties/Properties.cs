// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;
using Polytoria.Creator.Properties;
using Polytoria.Creator.UI.Misc;
using Polytoria.Datamodel;
using Polytoria.Datamodel.Creator;
using Polytoria.Shared;
using Polytoria.Utils;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;

namespace Polytoria.Creator.UI;

public sealed partial class Properties : TabContainer
{
	public static Properties Singleton { get; private set; } = null!;
	public Properties()
	{
		Singleton = this;
	}

	private static readonly Type _editable = typeof(EditableAttribute);
	private static readonly Type _obsolete = typeof(Attributes.ObsoleteAttribute);
	private PackedScene _propertiesPacked = GD.Load<PackedScene>("res://scenes/creator/docks/properties/properties_view.tscn");
	private static readonly Texture2D _arrowDown = GD.Load<Texture2D>("res://assets/textures/ui-icons/chevron-down.svg");
	private static readonly Texture2D _arrowRight = GD.Load<Texture2D>("res://assets/textures/ui-icons/chevron-right.svg");
	private static readonly Dictionary<string, bool> _foldedSections = [];
	private static readonly Dictionary<Type, PropertyInfo[]> _editableProperties = [];
	private static readonly StyleBoxFlat _headerStyle = new()
	{
		BgColor = new(0x161616ff),
		CornerRadiusTopLeft = 6,
		CornerRadiusTopRight = 6,
		CornerRadiusBottomRight = 6,
		CornerRadiusBottomLeft = 6,
		ExpandMarginLeft = 4,
		ContentMarginLeft = 2,
		ContentMarginTop = 4,
		ContentMarginRight = 6,
		ContentMarginBottom = 4
	};

	private static readonly Dictionary<World, PropertiesView> _gameToView = [];

	public void SwitchTo(World? game)
	{
		if (game == null || !_gameToView.TryGetValue(game, out PropertiesView? value))
		{
			CurrentTab = -1;
			return;
		}

		CurrentTab = GetTabIdxFromControl(value);
	}

	public void Insert(World game)
	{
		AddChild(_gameToView[game] = _propertiesPacked.Instantiate<PropertiesView>());
	}

	public static void Remove(World game)
	{
		if (_gameToView.Remove(game, out PropertiesView? container))
		{
			container.QueueFree();
			container.Dispose();
		}
	}

	public static void Show(Instance instance)
	{
		if (RefreshShown([instance])) return;
		WalkProperties(Clear(instance), [instance], instance.GetType(), true);
		SetShown([instance]);
	}

	public static void ShowMultiple(List<Instance> instances)
	{
		if (instances.Count == 0 || RefreshShown(instances)) return;
		VBoxContainer list = Clear(instances[0]);
		List<NetworkedObject> targets = [.. instances];

		foreach (Type commonType in GetCommonTypes(instances))
		{
#pragma warning disable IL2072 // Datamodel types has the reflections needed
			WalkProperties(list, targets, commonType, false);
#pragma warning restore IL2072
		}
		SetShown(instances);
	}

	/// <summary>
	/// Read the values again if the rows are already the ones of these instances
	/// </summary>
	private static bool RefreshShown(List<Instance> instances)
	{
		PropertiesView view = GetView(instances[0].Root);
		if (!view.ShownInstances.SequenceEqual(instances)) return false;

		view.TagsView.Show(instances);
		view.RefreshRows();
		return true;
	}

	private static void SetShown(List<Instance> instances)
	{
		PropertiesView view = GetView(instances[0].Root);
		view.ShownInstances = [.. instances];
		view.TagsView.Show(instances);
	}

	private static HashSet<Type> GetCommonTypes(List<Instance> instances)
	{
		HashSet<Type> commonTypes = [.. GetDatamodelTypes(instances[0].GetType())];
		foreach (Type type in instances.Select(instance => instance.GetType()).Distinct())
		{
			commonTypes.IntersectWith(GetDatamodelTypes(type));
		}

		return commonTypes;
	}

	private static IEnumerable<Type> GetDatamodelTypes(Type? type)
	{
		while (type != null && type.Namespace == "Polytoria.Datamodel")
		{
			yield return type;
			type = type.BaseType;
		}
	}

	public static VBoxContainer Clear(Instance instance)
	{
		return ClearRoot(instance.Root);
	}

	public static VBoxContainer ClearRoot(World root)
	{
		VBoxContainer list = _gameToView[root].PropertiesContainer;
		_gameToView[root].ShownInstances = [];
		_gameToView[root].TagsView.Show([]);

		foreach (Node child in list.GetChildren())
		{
			child.QueueFree();
		}

		return list;
	}

	public static PropertiesView GetView(World root)
	{
		return _gameToView[root];
	}

	private static PropertyInfo[] GetEditableProperties([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] Type type)
	{
		if (!_editableProperties.TryGetValue(type, out PropertyInfo[]? properties))
		{
			properties = [.. type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly).Where(IsEditable)];
			_editableProperties[type] = properties;
		}

		return properties;
	}

	private static bool IsEditable(PropertyInfo property)
	{
		if (!property.IsDefined(_editable, false)) return false;
		if (property.IsDefined(_obsolete, false)) return false;

		// Skip if is hidden
		if (property.GetCustomAttributeCached<EditableAttribute>() is { IsHidden: true }) return false;

		MethodInfo? getter = property.GetGetMethod(false);
		return getter != null && getter == getter.GetBaseDefinition();
	}

	private static void WalkProperties(VBoxContainer list, List<NetworkedObject> targets, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] Type type, bool withBaseTypes)
	{
		PropertyInfo[] properties = GetEditableProperties(type);
		bool folded = _foldedSections.GetValueOrDefault(type.Name);
		VBoxContainer layout = new() { MouseFilter = MouseFilterEnum.Ignore, Visible = !folded };

		foreach (PropertyInfo property in properties)
		{
			try
			{
				layout.AddChild(CreatePropertyControl(targets, property));
			}
			catch (Exception ex)
			{
				PT.PrintErr(ex);
			}
		}

		if (properties.Length > 0)
		{
			TextureRect icon = new()
			{
				Texture = Globals.LoadIcon(type.Name),
				ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
				StretchMode = TextureRect.StretchModeEnum.KeepAspect,
				CustomMinimumSize = new(18, 18)
			};

			Label title = new()
			{
				Text = type.Name,
				TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
				CustomMinimumSize = new(0, 18),
				SizeFlagsHorizontal = SizeFlags.ExpandFill,
			};
			title.AddThemeColorOverride("font_color", new(0xccccccff));
			title.AddThemeFontSizeOverride("font_size", 14);

			TextureRect arrow = new()
			{
				Texture = folded ? _arrowRight : _arrowDown,
				ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
				StretchMode = TextureRect.StretchModeEnum.KeepAspect,
				CustomMinimumSize = new(14, 14),
				Modulate = new(0x888888ff)
			};

			HBoxContainer hbox = new()
			{
				MouseFilter = MouseFilterEnum.Pass
			};
			hbox.AddChild(icon);
			hbox.AddChild(title);
			hbox.AddChild(arrow);

			PanelContainer header = new()
			{
				MouseDefaultCursorShape = CursorShape.PointingHand
			};
			header.AddThemeStyleboxOverride("panel", _headerStyle);
			header.AddChild(hbox);
			list.AddChild(header);
			list.AddChild(layout);

			header.GuiInput += (@event) =>
			{
				if (@event is InputEventMouseButton button && button.ButtonIndex == MouseButton.Left && button.Pressed)
				{
					ToggleSection(type.Name, layout, arrow);
				}
			};
		}

		if (withBaseTypes && type.BaseType?.Namespace == "Polytoria.Datamodel")
		{
			WalkProperties(list, targets, type.BaseType, true);
		}
	}

	private static void ToggleSection(string typeName, VBoxContainer layout, TextureRect arrow)
	{
		bool folded = _foldedSections.GetValueOrDefault(typeName);
		folded = !folded;
		_foldedSections[typeName] = folded;
		layout.Visible = !folded;
		arrow.Texture = folded ? _arrowRight : _arrowDown;
	}

	public static Control CreatePropertyControl(List<NetworkedObject> networkedObjects, PropertyInfo property)
	{
		HBoxContainer container = new();
		PropertyLabel t = new()
		{
			Text = property.Name,
			VerticalAlignment = VerticalAlignment.Center,
			TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
			CustomMinimumSize = new(88, 24),
			TooltipText = property.Name,
			MouseFilter = MouseFilterEnum.Pass,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
			SizeFlagsStretchRatio = 0.4f,
			Property = property
		};

		var editableAttr = property.GetCustomAttributeCached<EditableAttribute>();

		IProperty input = Globals.LoadProperty(property.PropertyType, editableAttr?.CustomPropertyControl);
		Control c = (Control)input;
		c.SizeFlagsStretchRatio = 0.6f;

		t.PropertyPair = input;

		container.AddChild(t);

		input.PropertyType = property.PropertyType;

		if (input is BooleanProperty)
		{
			// Special center for booleans
			c.SizeFlagsHorizontal = SizeFlags.Expand | SizeFlags.ShrinkCenter;
		}
		else
		{
			c.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		}

		container.AddChild((Node)input);

		// Wait one frame for property to be ready
		Callable.From(() =>
		{
			NetworkedObject first = networkedObjects[0];
			if (first.IsDeleted || !_gameToView.TryGetValue(first.Root, out PropertiesView? view)) return;

			CreatorHistory history = first.Root.CreatorContext.History;

			void refresh()
			{
				if (IsInstanceValid(c) && !first.IsDeleted) input.SetValue(property.GetValue(first));
			}

			void onPropertyChanged(string propName)
			{
				if (propName == property.Name) refresh();
			}

			void connect()
			{
				first.PropertyChanged.Connect<string>(onPropertyChanged);
				view.RefreshRequested += refresh;
			}

			void disconnect()
			{
				first.PropertyChanged.Disconnect<string>(onPropertyChanged);
				view.RefreshRequested -= refresh;
			}

			// Moving the dock takes the row out of the tree and puts it back
			c.TreeEntered += connect;
			c.TreeExiting += disconnect;
			if (c.IsInsideTree()) connect();
			refresh();

			object?[] readValues() => [.. networkedObjects.Select(property.GetValue)];

			object?[]? previewOldValues = null;

			if (input is ColorProperty clr)
			{
				clr.PreviewChanged += val =>
				{
					previewOldValues ??= readValues();
					foreach (NetworkedObject item in networkedObjects)
					{
						property.SetValue(item, val);
					}
				};
			}

			void valueChanged(object? val)
			{
				object?[] oldValues = previewOldValues ?? readValues();
				previewOldValues = null;

				// Pressing enter in a text field submits it even if the text is the same
				if (val is string && Array.TrueForAll(oldValues, val.Equals)) return;

				history.ChangeValue(
					$"Change property {property.Name}",
					networkedObjects.ToArray(),
					oldValues,
					val,
					(item, value) => property.SetValue(item, value),
					_ => refresh());
			}

			input.ValueChanged += valueChanged;
			t.Pasted += valueChanged;
		}).CallDeferred();

		return container;
	}
}
