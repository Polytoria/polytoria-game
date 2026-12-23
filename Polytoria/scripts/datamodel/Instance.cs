// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;
using Polytoria.Attributes;

#if CREATOR
using Polytoria.Creator.UI;
#endif
using Polytoria.Datamodel.Resources;
using Polytoria.Formats;
using Polytoria.Scripting;
using Polytoria.Networking.Synchronizers;
using Polytoria.Shared;
using Polytoria.Utils;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using System.Reflection;
using System.Text;

namespace Polytoria.Datamodel;

[Abstract]
[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)]
public partial class Instance : NetworkedObject
{
	private const float WaitChildWarningSec = 10.0f;

	private string? _legacyName = null;
	private string[] _tags = [];
	private bool _archivable;
	private Dictionary<string, Instance>? _legacyChild;
	internal Dictionary<string, Instance> legacyChild => _legacyChild ??= [];
	private bool _isHidden = false;
	private bool _editableChildren;
	private FileLinkAsset? _linkedModel;
	private Instance? _modelRoot;

	private Dictionary<string, Instance>? _nameToChild;
	internal Dictionary<string, Instance> NameToChild => _nameToChild ??= [];
	internal HashSet<string>? DuplicateNames;
	internal HashSet<string>? DuplicateLegacyNames;
	internal List<Instance> Children = [];
	private int _index;
	private bool _childIndicesDirty;

	/// <summary>
	/// Set while this instance is included in <see cref="World.InstanceCount"/>
	/// </summary>
	internal bool CountedInTree;

	/// <summary>
	/// Position in the children of the parent
	/// </summary>
	internal int Index
	{
		get
		{
			if (NetworkParent is Instance { _childIndicesDirty: true } parent) parent.RenumberChildren();
			return _index;
		}
		set => _index = value;
	}

	[ScriptProperty, IgnoreCleanup]
	public Instance? Parent
	{
		get
		{
			if (this is World)
			{
				return null;
			}

			return (Instance?)NetworkParent;
		}
		set
		{
			if (GetType().IsDefinedCached(typeof(StaticAttribute), false))
			{
				throw new InvalidOperationException("Cannot reparent a static class");
			}
			if (value != null && IsDeleted)
			{
				PT.PrintWarn($"Cannot set the parent of a destroyed object ({Name})");
				return;
			}
			if (value != null && value.IsDeleted)
			{
				PT.PrintWarn($"Cannot parent {Name} to a destroyed object");
				return;
			}
			if (value != null && (value == this || value.IsDescendantOf(this)))
			{
				PT.PrintWarn($"Cannot parent {Name} to itself or one of its descedants");
				return;
			}
			if (ModelRoot != null && value != null)
			{
				if (value != ModelRoot && !value.IsDescendantOf(ModelRoot))
				{
					throw new InvalidOperationException("Child cannot be reparented outside the root model");
				}
			}

			ParentOverride = value;
		}
	}

	/// <summary>
	/// Set parent without checks
	/// </summary>
	internal Instance? ParentOverride
	{
		get
		{
			if (this is World)
			{
				return null;
			}

			return (Instance?)NetworkParent;
		}
		set
		{
			NetworkedObject? oldParent = Parent;

			bool isTemp = false;
			bool chunkOverride = false;
			bool oldParentIsTemp = false;
			bool wasInTemporary = IsInTemporary;
			NetworkedObject[] descendants = wasInTemporary ? GetReplicateDescendants() : [];

			if (Root != null && value != null)
			{
				Temporary temporary = Root.TemporaryContainer;
				oldParentIsTemp = oldParent == temporary;
				chunkOverride = Root.Network != null && Root.Network.IsServer && oldParentIsTemp && !AutoReplicate;
				isTemp = value == temporary || value.IsDescendantOf(temporary);

				if (wasInTemporary && !isTemp)
				{
					if (chunkOverride)
					{
						NetworkReplicateSync.MarkChunkOverride([this, .. descendants]);
					}
				}
			}

			NetworkParent = value;

			// If set parent, invoke ready
			if (!isTemp && Root != null)
			{
				// Broadcast chunk if is replicated from Temporary
				if (chunkOverride)
				{
					// Call on next frame for descendants to finish initialize
					// this is kinda hacky
					Callable.From(() =>
					{
						if (IsDeleted) return;
						Root.Network.ReplicateSync.BroadcastChunk([this, .. Array.FindAll(descendants, d => !d.IsDeleted)]);
					}).CallDeferred();
				}

				// Rerun name enforcement in case of reparenting from temp, the only place where names are not kept unique
				foreach (NetworkedObject item in descendants)
				{
					if (item is Instance preI)
					{
						preI.RemoveNameFromParent();
					}
					item.ReenforceName();
					if (item is Instance postI)
					{
						postI.AddNameToParent();
					}
				}

				// NOTE: It's kinda verbose having AutoInvokeReadyOnParent too, but AutoInvokeReady solely won't work with instance created with .New()
				if (!IsPropReady && AutoInvokeReadyOnParent)
				{
					InvokePropReady();
				}
			}
		}
	}

	[CloneInclude, ScriptLegacyProperty("Name"), SyncVar]
	public string LegacyName
	{
		get => _legacyName ?? Name;
		set
		{
			RemoveLegacyNameFromParent();

			_legacyName = value;
			NameOverride = _legacyName;

			AddLegacyNameToParent();
		}
	}

	public string LuaPath
	{
		get
		{
			Instance? instance = this;
			List<string> ancestors = [];

			while (instance != null)
			{
				string? staticAlias = instance.GetType().GetCustomAttribute<StaticAttribute>(false)?.Alias;
				if (staticAlias != null)
				{
					ancestors.Add(staticAlias);
					break;
				}
				else
				{
					ancestors.Add(instance.Name);
				}
				instance = instance.Parent;
			}

			ancestors.Reverse();

			StringBuilder builder = new();
			bool first = true;

			foreach (string name in ancestors)
			{
				// can this name be accessed in Lua using dot.notation?
				// e.g. "Part" or "_Part", not "", "0Part", or "Part!"
				bool canAccessWithDot = name.Length != 0 &&
					(char.IsLetter(name[0]) || name[0] == '_') &&
					(name.Length == 1 || name.Skip(1).All(c => char.IsLetterOrDigit(c) || c == '_'));

				if (canAccessWithDot)
				{
					builder.Append(first ? name : '.' + name);
				}
				else
				{
					// convert name to ["bracket notation"]
					// also filter the name similar to Lua's %q format option just in
					// case it's Evil and can't be read by the interpreter

					builder.Capacity += name.Length + 4;
					builder.Append("[\"");

					foreach (char c in name)
					{
						switch (c)
						{
							case '"':
							case '\\':
							case '\n':
								builder.Append('\\');
								goto default;
							case '\r':
								builder.Append("\\r");
								break;
							case '\0':
								builder.Append("\\000");
								break;
							default:
								builder.Append(c);
								break;
						}
					}

					builder.Append("\"]");
				}
				first = false;
			}

			return builder.ToString();
		}
	}

	public bool IsHidden
	{
		get => _isHidden;
		set
		{
			if (_isHidden == value)
			{
				return;
			}

			_isHidden = value;
			InvokeHiddenChanged();
			OnPropertyChanged();
		}
	}

	[CloneInclude]
	public FileLinkAsset? LinkedModel
	{
		get => _linkedModel;
		set
		{
			BaseAsset.Assign(ref _linkedModel, value, this);
#if CREATOR
			Explorer.RefreshLinked(this);
#endif
		}
	}

	public Instance? ModelRoot
	{
		get => _modelRoot;
		set
		{
			if (_modelRoot != null && _modelRoot != value)
			{
				_modelRoot.UnregisterModelChild(this);
			}
			_modelRoot = value;
			_modelRoot?.RegisterModelChild(this);
#if CREATOR
			Explorer.RefreshLinked(this);
#endif
		}
	}


	// Copies of a model share the IDs of their children, so this can't be keyed by ID
	public HashSet<Instance> ModelChildren => field ??= new(ReferenceEqualityComparer.Instance);

	[Editable(IsHidden = true), DefaultValue(false)]
	public bool EditableChildren
	{
		get => _editableChildren;
		set
		{
			_editableChildren = value;
#if CREATOR
			Explorer.RefreshLinked(this);
#endif
		}
	}

	[Editable(IsHidden = true), ScriptProperty]
	public string[] Tags
	{
		get => _tags;
		set
		{
			if (_tags.SequenceEqual(value))
			{
				return;
			}

			string[] oldTags = _tags;
			_tags = value;

			foreach (string tag in value.Except(oldTags))
			{
				_tagAdded?.Invoke(tag);
			}

			foreach (string tag in oldTags.Except(value))
			{
				_tagRemoved?.Invoke(tag);
			}

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue(true)]
	public bool Archivable
	{
		get => _archivable;
		set
		{
			if (_archivable == value)
			{
				return;
			}

			_archivable = value;
			OnPropertyChanged();
		}
	}

	public bool IsInTemporary => IsDescendantOfClass<Temporary>();

	private PTSignal<Instance>? _childAdded;
	private PTSignal<Instance>? _childRemoved;
	private PTSignal<Instance>? _childDeleting;
	private PTSignal<Instance>? _childDeleted;
	private PTSignal<string>? _tagAdded;
	private PTSignal<string>? _tagRemoved;

	[ScriptProperty, IgnoreCleanup] public PTSignal<Instance> ChildAdded => _childAdded ??= new();
	[ScriptProperty, IgnoreCleanup] public PTSignal<Instance> ChildRemoved => _childRemoved ??= new();
	[ScriptProperty, IgnoreCleanup] public PTSignal<Instance> ChildDeleting => _childDeleting ??= new();
	[ScriptProperty, IgnoreCleanup] public PTSignal<Instance> ChildDeleted => _childDeleted ??= new();
	[ScriptProperty, IgnoreCleanup] public PTSignal<string> TagAdded => _tagAdded ??= new();
	[ScriptProperty, IgnoreCleanup] public PTSignal<string> TagRemoved => _tagRemoved ??= new();

	// Without creating the signals of objects that nobody listens to
	internal void InvokeChildAdded(Instance child) => _childAdded?.Invoke(child);
	internal void InvokeChildRemoved(Instance child) => _childRemoved?.Invoke(child);
	internal void InvokeChildDeleting(NetworkedObject child) => _childDeleting?.Invoke(child);
	internal void InvokeChildDeleted(NetworkedObject child) => _childDeleted?.Invoke(child);

	private protected override void DisconnectSignals()
	{
		base.DisconnectSignals();
		_childAdded?.DisconnectAll();
		_childRemoved?.DisconnectAll();
		_childDeleting?.DisconnectAll();
		_childDeleted?.DisconnectAll();
		_tagAdded?.DisconnectAll();
		_tagRemoved?.DisconnectAll();
	}

	internal void AddLegacyNameToParent()
	{
		if (_legacyName != null && Parent != null && !Parent.legacyChild.TryAdd(_legacyName, this))
		{
			(Parent.DuplicateLegacyNames ??= []).Add(_legacyName);
		}
	}

	internal void RemoveLegacyNameFromParent()
	{
		if (_legacyName != null && Parent != null && Parent.legacyChild.TryGetValue(_legacyName, out Instance? current) && current == this)
		{
			Parent.legacyChild.Remove(_legacyName);

			if (Parent.DuplicateLegacyNames?.Contains(_legacyName) != true)
				return;

			foreach (Instance child in Parent.Children)
			{
				if (child != this && child._legacyName == _legacyName)
				{
					Parent.legacyChild[_legacyName] = child;
					return;
				}
			}

			Parent.DuplicateLegacyNames.Remove(_legacyName);
		}
	}

	internal void AddNameToParent()
	{
		if (Name != null && Parent != null && !Parent.NameToChild.TryAdd(Name, this))
		{
			(Parent.DuplicateNames ??= []).Add(Name);
		}
	}

	internal void RemoveNameFromParent()
	{
		if (Parent != null && Name != null && Parent.NameToChild.TryGetValue(Name, out Instance? current) && current == this)
		{
			Parent.NameToChild.Remove(Name);

			if (Parent.DuplicateNames?.Contains(Name) != true)
				return;

			foreach (Instance child in Parent.Children)
			{
				if (child != this && child.Name == Name)
				{
					Parent.NameToChild[Name] = child;
					return;
				}
			}

			Parent.DuplicateNames.Remove(Name);
		}
	}

	/// <summary>
	/// Remove a child from <see cref="Children"/>
	/// </summary>
	internal void RemoveFromChildren(Instance child)
	{
		int position = GetChildPosition(child);
		if (position < 0) return;

		Children.RemoveAt(position);
		if (position < Children.Count) _childIndicesDirty = true;
	}

	/// <summary>
	/// Get the position in <see cref="Children"/>, or -1. <see cref="Index"/> can differ from it on clients, where a replicate sets it.
	/// </summary>
	private int GetChildPosition(Instance child)
	{
		// Clearing a parent removes its first child again and again, while the indices of the others get more outdated each time
		if (Children.Count > 0 && ReferenceEquals(Children[0], child)) return 0;

		// Removals only move siblings to the front, so the child is normally at or shortly before its last known index
		int position = SearchBackwards(child, Math.Min(child._index, Children.Count - 1));
		return position >= 0 ? position : SearchBackwards(child, Children.Count - 1);
	}

	private int SearchBackwards(Instance child, int position)
	{
		while (position >= 0 && !ReferenceEquals(Children[position], child)) position--;
		return position;
	}

	private void RenumberChildren()
	{
		for (int i = 0; i < Children.Count; i++)
		{
			Children[i]._index = i;
		}
		_childIndicesDirty = false;
	}

	[ScriptMethod]
	public Instance[] GetDescendants()
	{
		List<Instance> instances = [];
		AddDescendants(instances);
		return [.. instances];
	}

	private void AddDescendants(List<Instance> instances)
	{
		foreach (Instance child in Children)
		{
			instances.Add(child);
			child.AddDescendants(instances);
		}
	}

	[ScriptMethod]
	public Instance? FindChild(string name)
	{
		return name != null ? _nameToChild?.GetValueOrDefault(name) : null;
	}

	public T? FindChild<T>(string name) where T : Instance
	{
		// Deleting this instance clears Children but not the name lookup
		return Children.Count > 0 ? (T?)FindChild(name) : null;
	}

	[ScriptMethod]
	public async Task<Instance?> WaitChild(string name, float? timeoutSec = null)
	{
		Instance? child = FindChild(name);
		if (child != null)
		{
			return child;
		}
		TaskCompletionSource<Instance> tcs = new();
		void OnChildAdded(Instance newChild)
		{
			if (newChild.Name == name)
			{
				tcs.TrySetResult(newChild);
				ChildAdded.Disconnect(OnChildAdded);
			}
		}
		ChildAdded.Connect(OnChildAdded);

		using CancellationTokenSource warningCts = new();

		Task warningTask = Task.Run(async () =>
		{
			try
			{
				await Task.Delay(TimeSpan.FromSeconds(WaitChildWarningSec), warningCts.Token);
				if (!tcs.Task.IsCompleted)
				{
					PT.PrintWarn($"Possible infinite yield: WaitChild has been waiting for '{name}' for more than {WaitChildWarningSec}s.");
				}
			}
			catch (OperationCanceledException) { }
		});

		if (timeoutSec.HasValue)
		{
			Task timeoutTask = Task.Delay(TimeSpan.FromSeconds(timeoutSec.Value));
			Task completedTask = await Task.WhenAny(tcs.Task, timeoutTask);
			ChildAdded.Disconnect(OnChildAdded);
			// cancel warning if completed
			warningCts.Cancel();
			if (completedTask == timeoutTask)
			{
				return null;
			}
			return await tcs.Task;
		}

		try
		{
			return await tcs.Task;
		}
		finally
		{
			// cancel warning if completed
			warningCts.Cancel();
		}
	}

	public async Task<T?> WaitChild<T>(string name, float? timeoutSec = null) where T : Instance
	{
		return (T?)await WaitChild(name, timeoutSec);
	}


	[ScriptLegacyMethod("FindChild")]
	public Instance? LegacyFindChild(string name)
	{
		if (name == null) return null;

		if (legacyChild.TryGetValue(name, out Instance? val))
		{
			if (val.Parent == this && val.LegacyName == name) return val;

			// The entry was added before the child was renamed or removed
			legacyChild.Remove(name);
			foreach (Instance other in Children)
			{
				if (other.LegacyName != name) continue;
				legacyChild[name] = other;
				return other;
			}
		}

		if (NameToChild.TryGetValue(name, out Instance? child) && child.LegacyName == name)
		{
			return child;
		}

		return null;
	}

	[ScriptMethod]
	public Instance? FindChildByClass(string className)
	{
		foreach (Instance child in Children)
		{
			if (child.ClassName == className)
			{
				return child;
			}
		}

		return null;
	}

	[ScriptMethod]
	public Instance? FindChildWithTag(string tag)
	{
		foreach (Instance child in Children)
		{
			if (child.HasTag(tag))
			{
				return child;
			}
		}

		return null;
	}

	[ScriptMethod]
	public Instance? FindDescendant(string path)
	{
		string[] separatedPath = path.Split('.');
		Instance? inst = this;

		foreach (string segment in separatedPath)
		{
			inst = inst.FindChild(segment);
			if (inst == null)
			{
				return null;
			}
		}

		return inst;
	}

	[ScriptMethod]
	public Instance[] GetChildrenWithTag(string tag)
	{
		List<Instance> instances = [];
		foreach (Instance child in Children)
		{
			if (child.HasTag(tag))
			{
				instances.Add(child);
			}
		}

		return [.. instances];
	}

	[ScriptMethod]
	public Instance[] GetDescendantsWithTag(string tag)
	{
		List<Instance> des = [];
		AddDescendants(des);
		des.RemoveAll(child => !child.HasTag(tag));
		return [.. des];
	}

	[ScriptMethod]
	public Instance? FindAncestorByClass(string className)
	{
		Instance? parent = Parent;
		while (parent != null)
		{
			Type? currentType = parent.GetType();
			// Check current type and all base types
			while (currentType != null)
			{
				if (currentType.Name == className)
					return parent;
				currentType = currentType.BaseType;
			}
			parent = parent.Parent;
		}
		return null;
	}

	[ScriptLegacyMethod("FindChildByClass")]
	public Instance? LegacyFindChildByClass(string className)
	{
		return FindChildByClass(XmlFormat.ConvertClassName(className));
	}

	[ScriptMethod]
	public Instance? FindChildByIndex(int index)
	{
		if (index < 0 || index >= Children.Count) return null;
		return Children[index];
	}

	[ScriptMethod]
	public void MoveChild(Instance child, int index)
	{
		if (child.Parent != this) return;

		InternalMoveChild(child, index);

		// Root may not be available
		if (Root != null && Root.Network != null && Root.Network.IsServer)
		{
			Rpc(nameof(NetMoveChild), child.Name, index);
		}
	}

	[NetRpc(Networking.AuthorityMode.Authority, TransferMode = Networking.TransferMode.Reliable)]
	private void NetMoveChild(string name, int index)
	{
		if (RemoteSenderId != 1) return;
		if (FindChild(name) is Instance child) InternalMoveChild(child, index);
	}

	private void InternalMoveChild(Instance child, int index)
	{
		int childIndex = GetChildPosition(child);
		if (childIndex < 0) return;

		int targetIndex = Math.Clamp(index, 0, Children.Count - 1);

		if (childIndex == targetIndex)
		{
			return;
		}

		Children.RemoveAt(childIndex);
		Children.Insert(targetIndex, child);
		RenumberChildren();

#if CREATOR
		Explorer.Move(child);
#endif
		if (Node.IsInstanceValid(child.GDNode) && child.GDNode.GetParent() == SlotNode)
		{
			// Godot counts a negative index from the end, scripts can rely on -1 to draw a child on top
			SlotNode.MoveChild(child.GDNode, index < 0 ? index : GetNodeIndex(child, targetIndex));
		}

		child.PostIndexMove();
	}

	/// <summary>
	/// Get the node index that places a child after the given number of siblings. The slot can also contain nodes that belong
	/// to no child, such as the background of a view.
	/// </summary>
	private int GetNodeIndex(Instance child, int siblingsBefore)
	{
		int nodeCount = SlotNode.GetChildCount();
		// Only UI is drawn in the order of its nodes
		if (nodeCount == Children.Count || child.GDNode is not CanvasItem) return siblingsBefore;

		int nodeIndex = 0;
		for (int i = 0; i < nodeCount; i++)
		{
			Node node = SlotNode.GetChild(i);
			if (node == child.GDNode) continue;
			if (GetNetObjFromProxy(node) != null && siblingsBefore-- == 0) break;
			nodeIndex++;
		}
		return nodeIndex;
	}

#if CREATOR
	public virtual void CreatorSelected() { }

	public virtual void CreatorDeselected() { }
#endif

	public override void EnterTree()
	{
		IsHidden = IsDescendantOfClass<HiddenBase>();

#if CREATOR
		Explorer.Singleton?.Insert(this);
#endif
		base.EnterTree();
	}

	public override void Init()
	{
		base.Init();
#if CREATOR
		Renamed.Connect(OnRenamed);
#endif
	}

#if CREATOR
	private void OnRenamed()
	{
		Explorer.Rename(this);
	}
#endif

	public override void PostReparent()
	{
		base.PostReparent();
#if CREATOR
		if (Parent != null)
		{
			Explorer.Reparent(this, Parent);
		}
#endif
	}

	/// <summary>
	/// Fires when this object's index has been moved
	/// </summary>
	public virtual void PostIndexMove() { }

	[ScriptMethod]
	public Instance[] GetChildren()
	{
		return [.. Children];
	}

	[ScriptMethod]
	public Instance[] GetChildrenOfClass(string className)
	{
		List<Instance> instances = [];

		foreach (Instance item in Children)
		{
			if (item.ClassName == className)
			{
				instances.Add(item);
			}
		}

		return [.. instances];
	}

	[ScriptLegacyMethod("GetChildrenOfClass")]
	public Instance[] LegacyGetChildrenOfClass(string className)
	{
		return GetChildrenOfClass(XmlFormat.ConvertClassName(className));
	}

	public T[] GetChildrenOfClass<T>() where T : Instance
	{
		List<T> instances = [];
		foreach (Instance item in Children)
		{
			if (item is T typedItem)
			{
				instances.Add(typedItem);
			}
		}
		return [.. instances];
	}

	public override void Ready()
	{
		foreach (Instance n in GetChildren())
		{
			if (!legacyChild.TryAdd(n.LegacyName, n))
				(DuplicateLegacyNames ??= []).Add(n.LegacyName);
		}

		base.Ready();
	}

	public override void PreDelete()
	{
		base.PreDelete();
		ModelRoot?.UnregisterModelChild(this);
		Children.Clear();
#if CREATOR
		Renamed.Disconnect(OnRenamed);
		Explorer.Remove(this);
		Root?.CreatorContext?.Selections.Deselect(this);
#endif
	}

	[ScriptMethod]
	public bool IsAncestorOf(Instance instance)
	{
		Instance? parent = instance.Parent;
		while (parent != null)
		{
			if (parent == this)
				return true;
			parent = parent.Parent;
		}
		return false;
	}

	[ScriptMethod]
	public bool IsDescendantOf(Instance instance)
	{
		Instance? parent = Parent;
		while (parent != null)
		{
			if (parent == instance)
				return true;
			parent = parent.Parent;
		}
		return false;
	}

	[ScriptMethod]
	public bool IsDescendantOfClass(string className)
	{
		Instance? parent = Parent;

		while (parent != null)
		{
			Type? currentType = parent.GetType();
			while (currentType != null && currentType != typeof(object))
			{
				if (currentType.Name == className)
					return true;
				if (currentType == typeof(NetworkedObject))
					break;
				currentType = currentType.BaseType;
			}
			parent = parent.Parent;
		}
		return false;
	}

	public bool IsDescendantOfClass<T>()
	{
		Instance? parent = Parent;
		while (parent != null)
		{
			if (parent is T)
				return true;
			parent = parent.Parent;
		}
		return false;
	}

	[ScriptMethod("New")]
	public static Instance? ScriptNew([ScriptingCaller] Script caller, string className, Instance? parent = null)
	{
		return NewStatic(className, parent, caller.Root);
	}

	public Instance? New(string className, Instance? parent = null)
	{
		return NewStatic(className, parent, Root);
	}

	public static Instance? NewStatic(string className, Instance? parent = null, World? root = null)
	{
		NetworkedObject obj = NewInternal(className, parent, root);
		if (obj is not Instance)
		{
			obj.Destroy();
			return null;
		}
		return (Instance)obj;
	}

	[ScriptLegacyMethod("New")]
	public static Instance? LegacyNew([ScriptingCaller] Script caller, string className, Instance? parent = null)
	{
		Instance? i = NewStatic(XmlFormat.ConvertClassName(className), parent, caller.Root);
		if (i != null)
		{
			if (parent == null)
			{
				i.Parent = caller.Root.Environment;
			}
			return i;
		}
		return null;
	}

#if CREATOR
	public void SaveModel()
	{
		if (LinkedModel == null) return;
		Root.LinkedSession.SaveModel(this, LinkedModel.LinkedPath!);
	}

	public void DetachModel()
	{
		LinkedModel = null;

		foreach (Instance item in GetDescendants())
		{
			if (item.ModelRoot == this)
			{
				item.ModelRoot = null;
			}
		}
	}
#endif

	public void RegisterModelChild(Instance i)
	{
		ModelChildren.Add(i);
	}

	public void UnregisterModelChild(Instance i)
	{
		ModelChildren.Remove(i);
	}

	[ScriptMethod]
	public void AddTag(string tag)
	{
		if (string.IsNullOrEmpty(tag) || Tags.Contains(tag))
			return;

		Tags = [.. Tags, tag];
		// Notified in Tags setter
	}

	[ScriptMethod]
	public void RemoveTag(string tag)
	{
		if (string.IsNullOrEmpty(tag) || !Tags.Contains(tag))
			return;

		Tags = [.. Tags.Where(t => t != tag)];
		// Notified in Tags setter
	}

	[ScriptMethod]
	public bool HasTag(string tag)
	{
		return Tags.Contains(tag);
	}

	private void InvokeHiddenChanged()
	{
		// Put in callable so when reparented to another hidden it doesn't stack
		bool myVal = _isHidden;
		PT.CallDeferred(() =>
		{
			if (_isHidden != myVal) return;
			if (IsDeleted) return;
			HiddenChanged(_isHidden);
		});
	}

	[ScriptMethod]
	public void Reparent(Instance to)
	{
		Parent = to;
	}

	[ScriptMethod]
	public new Instance? GetParent()
	{
		return Parent;
	}

	[ScriptMethod]
	public void SetParent(Instance newParent)
	{
		Parent = newParent;
	}

	public virtual void HiddenChanged(bool to) { }
}
