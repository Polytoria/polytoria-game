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
	internal Dictionary<string, Instance>? legacyChild;
	private bool _isHidden = false;
	private bool _editableChildren;
	private FileLinkAsset? _linkedModel;
	private Instance? _modelRoot;

	private Dictionary<string, Instance>? _nameToChild;
	internal HashSet<string>? DuplicateNames;
	internal HashSet<string>? DuplicateLegacyNames;
	internal List<Instance> Children = [];
	internal int Index = 0;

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
			bool isTemp = false;
			bool chunkOverride = false;

			if (Root != null && value != null)
			{
				Temporary temporary = Root.TemporaryContainer;
				chunkOverride = Root.Network?.IsServer == true && Parent == temporary && !AutoReplicate;
				isTemp = value == temporary || value.IsDescendantOf(temporary);
			}

			// Snapshot before callbacks can modify the subtree. Nothing consumes it in Temporary.
			NetworkedObject[] descendants = isTemp ? [] : GetReplicateDescendants();
			if (chunkOverride && !isTemp && IsInTemporary)
			{
				NetworkReplicateSync.MarkChunkOverride([this, .. descendants]);
			}

			NetworkParent = value;

			// If set parent, invoke ready
			if (!isTemp && Root != null)
			{
				// Broadcast chunk if is replicated from Temporary
				if (chunkOverride)
				{
					BroadcastChunkDeferred(descendants);
				}

				// Rerun name enforcement in case of reparenting from temp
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

	private void BroadcastChunkDeferred(NetworkedObject[] descendants)
	{
		// Defer until descendants finish initializing.
		Callable.From(() =>
		{
			if (IsDeleted) return;
			Root.Network.ReplicateSync.BroadcastChunk([this, .. Array.FindAll(descendants, static d => !d.IsDeleted)]);
		}).CallDeferred();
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
			if (_linkedModel != null && _linkedModel != value)
			{
				_linkedModel.UnlinkFrom(this);
			}
			_linkedModel = value;
			if (_linkedModel != null)
			{
				_linkedModel.LinkTo(this);
#if CREATOR
				Explorer.RefreshLinked(this);
			}
			else
			{
				Explorer.RefreshLinked(this);
#endif
			}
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


	public Dictionary<string, Instance> ModelChildren = [];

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

			if (_tagAdded?.HasConnections == true)
			{
				foreach (string tag in value.Except(oldTags))
					_tagAdded.InvokeOne(tag);
			}

			if (_tagRemoved?.HasConnections == true)
			{
				foreach (string tag in oldTags.Except(value))
					_tagRemoved.InvokeOne(tag);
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

	internal PTSignal<Instance>? ChildAddedSignal;
	internal PTSignal<Instance>? ChildRemovedSignal;
	internal PTSignal<Instance>? ChildDeletingSignal;
	internal PTSignal<Instance>? ChildDeletedSignal;
	private PTSignal<string>? _tagAdded;
	private PTSignal<string>? _tagRemoved;

	[ScriptProperty, IgnoreCleanup] public PTSignal<Instance> ChildAdded { get => ChildAddedSignal ??= new(); private set => ChildAddedSignal = value; }
	[ScriptProperty, IgnoreCleanup] public PTSignal<Instance> ChildRemoved { get => ChildRemovedSignal ??= new(); private set => ChildRemovedSignal = value; }
	[ScriptProperty, IgnoreCleanup] public PTSignal<Instance> ChildDeleting { get => ChildDeletingSignal ??= new(); private set => ChildDeletingSignal = value; }
	[ScriptProperty, IgnoreCleanup] public PTSignal<Instance> ChildDeleted { get => ChildDeletedSignal ??= new(); private set => ChildDeletedSignal = value; }
	[ScriptProperty, IgnoreCleanup] public PTSignal<string> TagAdded { get => _tagAdded ??= new(); private set => _tagAdded = value; }
	[ScriptProperty, IgnoreCleanup] public PTSignal<string> TagRemoved { get => _tagRemoved ??= new(); private set => _tagRemoved = value; }

	internal override void DisconnectSignals()
	{
		base.DisconnectSignals();
		ChildAddedSignal?.DisconnectAll(false);
		ChildRemovedSignal?.DisconnectAll(false);
		ChildDeletingSignal?.DisconnectAll(false);
		ChildDeletedSignal?.DisconnectAll(false);
		_tagAdded?.DisconnectAll(false);
		_tagRemoved?.DisconnectAll(false);
	}

	internal void AddLegacyNameToParent()
	{
		if (_legacyName != null && Parent != null && !(Parent.legacyChild ??= []).TryAdd(_legacyName, this))
		{
			(Parent.DuplicateLegacyNames ??= []).Add(_legacyName);
		}
	}

	internal void RemoveLegacyNameFromParent()
	{
		if (_legacyName != null && Parent?.legacyChild?.TryGetValue(_legacyName, out Instance? current) == true && current == this)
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
		if (Name != null && Parent != null && !(Parent._nameToChild ??= []).TryAdd(Name, this))
		{
			(Parent.DuplicateNames ??= []).Add(Name);
		}
	}

	internal void RemoveNameFromParent()
	{
		if (Name != null && Parent?._nameToChild?.TryGetValue(Name, out Instance? current) == true && current == this)
		{
			Parent._nameToChild.Remove(Name);

			if (Parent.DuplicateNames?.Contains(Name) != true)
				return;

			foreach (Instance child in Parent.Children)
			{
				if (child != this && child.Name == Name)
				{
					Parent._nameToChild[Name] = child;
					return;
				}
			}

			Parent.DuplicateNames.Remove(Name);
		}
	}

	[ScriptMethod]
	public Instance[] GetDescendants()
	{
		if (Children.Count == 0) return [];

		// Size the snapshot once, without building and copying a list at every level.
		Instance[] snapshot = new Instance[CountDescendants()];
		CopyDescendants(snapshot, 0);
		return snapshot;
	}

	private int CountDescendants()
	{
		int count = Children.Count;
		foreach (Instance child in Children)
		{
			if (child.Children.Count != 0)
				count += child.CountDescendants();
		}
		return count;
	}

	private int CopyDescendants(Instance[] snapshot, int index)
	{
		foreach (Instance child in Children)
		{
			snapshot[index++] = child;
			if (child.Children.Count != 0)
				index = child.CopyDescendants(snapshot, index);
		}
		return index;
	}

	[ScriptMethod]
	public Instance? FindChild(string name)
	{
		return name != null && _nameToChild != null && _nameToChild.TryGetValue(name, out Instance? child) ? child : null;
	}

	internal Instance? FindChild(ReadOnlySpan<char> name)
	{
		return _nameToChild != null && _nameToChild.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(name, out Instance? child)
			? child : null;
	}

	public T? FindChild<T>(string name) where T : Instance
	{
		// Temporary can have duplicates. In that case the typed API follows child order.
		if (DuplicateNames?.Contains(name) != true) return (T?)FindChild(name);

		foreach (Instance child in Children)
		{
			if (child.Name == name)
			{
				return (T)child;
			}
		}

		return default;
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

		if (legacyChild?.TryGetValue(name, out Instance? val) == true)
		{
			return val;
		}

		if (_nameToChild?.TryGetValue(name, out Instance? child) == true && child.LegacyName == name)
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
		ArgumentNullException.ThrowIfNull(path);
		int separator = path.IndexOf('.');
		if (separator < 0) return FindChild(path);

		ReadOnlySpan<char> remaining = path;
		Instance? inst = this;
		do
		{
			inst = inst.FindChild(remaining[..separator]);
			if (inst == null) return null;
			remaining = remaining[(separator + 1)..];
			separator = remaining.IndexOf('.');
		}
		while (separator >= 0);
		return inst.FindChild(remaining);
	}

	[ScriptMethod]
	public Instance[] GetChildrenWithTag(string tag)
	{
		if (Children.Count == 0) return [];
		List<Instance>? matches = null;
		CollectTagged(ref matches, tag, recursive: false);
		return matches?.ToArray() ?? [];
	}

	[ScriptMethod]
	public Instance[] GetDescendantsWithTag(string tag)
	{
		if (Children.Count == 0) return [];
		List<Instance>? matches = null;
		CollectTagged(ref matches, tag, recursive: true);
		return matches?.ToArray() ?? [];
	}

	private void CollectTagged(ref List<Instance>? matches, string tag, bool recursive)
	{
		foreach (Instance child in Children)
		{
			if (child.HasTag(tag))
				(matches ??= []).Add(child);
			if (recursive && child.Children.Count != 0)
				child.CollectTagged(ref matches, tag, true);
		}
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
		InternalMoveChild(child.Name, index);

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
		InternalMoveChild(name, index);
	}

	internal void InternalMoveChild(string childName, int index)
	{
		Instance? child = FindChild(childName);
		if (child == null) return;

		int childIndex = Children.IndexOf(child);

		if (childIndex == -1)
		{
			throw new InvalidOperationException("Child is not a child of this instance");
		}

		int targetIndex = Math.Clamp(index, 0, Children.Count - 1);

		if (childIndex == targetIndex)
		{
			return;
		}

		Children.RemoveAt(childIndex);
		Children.Insert(targetIndex, child);

		for (int i = 0; i < Children.Count; i++)
		{
			Children[i].Index = i;
		}

#if CREATOR
		Explorer.Move(child, index);
#endif
		if (child.GDNode != null)
		{
			GDNode?.MoveChild(child.GDNode, index);
		}

		child.PostIndexMove();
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
		return Children.ToArray();
	}

	[ScriptMethod]
	public Instance[] GetChildrenOfClass(string className)
	{
		int count = 0;
		foreach (Instance item in Children)
			if (item.ClassName == className) count++;
		if (count == 0) return [];
		if (count == Children.Count) return GetChildren();

		Instance[] result = new Instance[count];
		int index = 0;
		foreach (Instance item in Children)
			if (item.ClassName == className) result[index++] = item;
		return result;
	}

	[ScriptLegacyMethod("GetChildrenOfClass")]
	public Instance[] LegacyGetChildrenOfClass(string className)
	{
		return GetChildrenOfClass(XmlFormat.ConvertClassName(className));
	}

	public T[] GetChildrenOfClass<T>() where T : Instance
	{
		int count = 0;
		foreach (Instance item in Children)
			if (item is T) count++;
		if (count == 0) return [];

		T[] result = new T[count];
		int index = 0;
		foreach (Instance item in Children)
			if (item is T typedItem) result[index++] = typedItem;
		return result;
	}

	public override void Ready()
	{
		foreach (Instance n in Children)
		{
			if (!(legacyChild ??= []).TryAdd(n.LegacyName, n))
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

	public Instance? GetModelChildFromID(string objID)
	{
		return ModelChildren.TryGetValue(objID, out Instance? instance) ? instance : null;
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
		ModelChildren.Add(i.ObjectID, i);
	}

	public void UnregisterModelChild(Instance i)
	{
		ModelChildren.Remove(i.ObjectID);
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
		Callable.From(() =>
		{
			if (_isHidden != myVal) return;
			if (IsDeleted) return;
			HiddenChanged(_isHidden);
		}).CallDeferred();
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
