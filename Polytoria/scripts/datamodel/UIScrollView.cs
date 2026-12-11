// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using Godot;
using Polytoria.Attributes;
using Polytoria.Client.UI;
using Polytoria.Scripting.Datatypes;

namespace Polytoria.Datamodel;

[Instantiable]
public partial class UIScrollView : UIContainer
{
	private TouchScrollContainer _scrollContainer = null!;
	private ScrollModeEnum _horizontalScrollMode = ScrollModeEnum.Auto;
	private ScrollModeEnum _verticalScrollMode = ScrollModeEnum.Auto;
	private bool _shouldAutoScroll = true;
	private bool _autoScroll = false;
	private float _bottomThreshold = 10.0f;

	[Editable, ScriptProperty, DefaultValue(ScrollModeEnum.Auto)]
	public ScrollModeEnum HorizontalScrollMode
	{
		get => _horizontalScrollMode;
		set
		{
			_horizontalScrollMode = value;

			_scrollContainer.HorizontalScrollMode = value switch
			{
				ScrollModeEnum.Disabled => ScrollContainer.ScrollMode.Disabled,
				ScrollModeEnum.Auto => ScrollContainer.ScrollMode.Auto,
				ScrollModeEnum.AlwaysShow => ScrollContainer.ScrollMode.ShowAlways,
				ScrollModeEnum.NeverShow => ScrollContainer.ScrollMode.ShowNever,
				_ => ScrollContainer.ScrollMode.Auto
			};

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue(ScrollModeEnum.Auto)]
	public ScrollModeEnum VerticalScrollMode
	{
		get => _verticalScrollMode;
		set
		{
			_verticalScrollMode = value;

			_scrollContainer.VerticalScrollMode = value switch
			{
				ScrollModeEnum.Disabled => ScrollContainer.ScrollMode.Disabled,
				ScrollModeEnum.Auto => ScrollContainer.ScrollMode.Auto,
				ScrollModeEnum.AlwaysShow => ScrollContainer.ScrollMode.ShowAlways,
				ScrollModeEnum.NeverShow => ScrollContainer.ScrollMode.ShowNever,
				_ => ScrollContainer.ScrollMode.Auto
			};

			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue(false)]
	public bool AutoScroll
	{
		get => _autoScroll;
		set
		{
			var vScroll = _scrollContainer.GetVScrollBar();
			if (value && _autoScroll != value)
			{
				vScroll.ValueChanged += OnScrollValueChanged;
				vScroll.Changed += HandleAutoScroll;
			}
			else if (!value && _autoScroll != value)
			{
				vScroll.ValueChanged -= OnScrollValueChanged;
				vScroll.Changed -= HandleAutoScroll;
			}
			_autoScroll = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, DefaultValue(10.0)]
	public float BottomThreshold
	{
		get => _bottomThreshold;
		set
		{
			_bottomThreshold = Math.Max(value, 0);
			OnPropertyChanged();
		}
	}

	[ScriptProperty]
	public int ScrollVertical
	{
		get => _scrollContainer.ScrollVertical;
		set
		{
			Callable.From(() =>
			{
				_scrollContainer.ScrollVertical = value;
				OnPropertyChanged();
			}).CallDeferred();
		}
	}

	[ScriptProperty]
	public int ScrollHorizontal
	{
		get => _scrollContainer.ScrollHorizontal;
		set
		{
			Callable.From(() =>
			{
				_scrollContainer.ScrollHorizontal = value;
				OnPropertyChanged();
			}).CallDeferred();
		}
	}

	[Editable, ScriptProperty, DefaultValue(false)]
	public bool ScrollHorizontalByDefault
	{
		get => _scrollContainer.ScrollHorizontalByDefault;
		set
		{
			_scrollContainer.ScrollHorizontalByDefault = value;
			OnPropertyChanged();
		}
	}

	[ScriptMethod]
	public double GetMaxHorizontalScroll()
	{
		return _scrollContainer.GetHScrollBar().MaxValue;
	}

	[ScriptMethod]
	public double GetMaxVerticalScroll()
	{
		return _scrollContainer.GetVScrollBar().MaxValue;
	}

	[ScriptMethod]
	public bool IsAtBottom()
	{
		VScrollBar vScroll = _scrollContainer.GetVScrollBar();
		return vScroll.Value + BottomThreshold >= (vScroll.MaxValue - vScroll.Page);
	}

	[ScriptMethod]
	public bool WasAtBottom()
	{
		return _shouldAutoScroll;
	}

	[ScriptMethod]
	public void Scroll(double horizontal, double vertical)
	{
		Callable.From(() =>
		{
			var hScroll = _scrollContainer.GetHScrollBar();
			var vScroll = _scrollContainer.GetVScrollBar();
			vScroll.Value = Math.Clamp(vertical, vScroll.MinValue, vScroll.MaxValue);
			hScroll.Value = Math.Clamp(horizontal, hScroll.MinValue, hScroll.MaxValue);
		}).CallDeferred();
	}

	[ScriptMethod]
	public void ScrollH(double horizontal)
	{
		Callable.From(() =>
		{
			var hScroll = _scrollContainer.GetHScrollBar();
			hScroll.Value = horizontal;
		}).CallDeferred();
	}

	[ScriptMethod]
	public void ScrollV(double vertical)
	{
		Callable.From(() =>
		{
			var vScroll = _scrollContainer.GetVScrollBar();
			vScroll.Value = vertical;
		}).CallDeferred();
	}

	[ScriptMethod(ConvertParamsToGD = false)]
	public void ScrollTo(UIField instance, PTVector2? offset = null)
	{
		Callable.From(() =>
		{
			var hScroll = _scrollContainer.GetHScrollBar();
			var vScroll = _scrollContainer.GetVScrollBar();
			var content = _scrollContainer.GetChild<Control>(0);
			Vector2 targetPos = instance.NodeControl.GlobalPosition - content.GlobalPosition;
			Vector2 targetCenter = targetPos + (instance.AbsoluteSize / 2.0f) - (AbsoluteSize / 2.0f);
			Scroll(
				targetCenter.X + (int)Math.Floor(offset?.X ?? 0), 
				targetCenter.Y + (int)Math.Floor(offset?.Y ?? 0)
			);
		}).CallDeferred();
	}

	[ScriptMethod]
	public void ScrollToBottom()
	{
		Callable.From(() =>
		{
			var vScroll = _scrollContainer.GetVScrollBar();
			vScroll.Value = vScroll.MaxValue;
		}).CallDeferred();
	}

	[ScriptMethod]
	public void ScrollToTop()
	{
		Callable.From(() =>
		{
			var vScroll = _scrollContainer.GetVScrollBar();
			vScroll.Value = vScroll.MinValue;
		}).CallDeferred();
	}

	private void OnScrollValueChanged(double value)
	{
		_shouldAutoScroll = IsAtBottom();
	}

	private void HandleAutoScroll()
	{
		if (_shouldAutoScroll)
		{
			ScrollToBottom();
		}
	}

	public override Node CreateGDNode()
	{
		return new TouchScrollContainer();
	}

	public override void InitGDNode()
	{
		_scrollContainer = (TouchScrollContainer)GDNode;
		base.InitGDNode();
	}

	public override void Init()
	{
		base.Init();

		ClipDescendants = true;

		// Scroll to start at the last frame
		Callable.From(() =>
		{
			Callable.From(() =>
			{
				if (IsDeleted) return;
				_scrollContainer.ScrollHorizontal = 0;
				_scrollContainer.ScrollVertical = 0;
			}).CallDeferred();
		}).CallDeferred();
	}

	[ScriptEnum("UIScrollMode")]
	public enum ScrollModeEnum
	{
		Disabled,
		Auto,
		AlwaysShow,
		NeverShow
	}
}
