using Godot;
using Polytoria.Attributes;

namespace Polytoria.Datamodel;

[Instantiable]
public partial class UIAspectRatioRestraint : Instance
{
	private DominantAxisEnum _dominantAxis = default;
	private AspectRatioScaleTypeEnum _scaleType = default;
	private float _aspectRatio = 1;

	[Editable, ScriptProperty]
	public DominantAxisEnum DominantAxis
	{
		get => _dominantAxis;
		set
		{
			_dominantAxis = value;
			OnPropertyChanged();
			UpdateParentSize();
		}
	}
	[Editable, ScriptProperty]
	public AspectRatioScaleTypeEnum ScaleType
	{
		get => _scaleType;
		set
		{
			_scaleType = value;
			OnPropertyChanged();
			UpdateParentSize();
		}
	}
	[Editable, ScriptProperty]
	public float AspectRatio
	{
		get => _aspectRatio;
		set
		{
			if (value == _aspectRatio) return;
			_aspectRatio = value;
			OnPropertyChanged();
			UpdateParentSize();
		}
	}

	private void UpdateParentSize()
	{
		if (Parent is not UIField field || field.NodeControl == null) return;
		field.RecomputeTransform();
	}

	// The parent only knows about this restraint once the tree change is done, so its layout has to wait
	public override void EnterTree()
	{
		(Parent as UIField)?.QueueRecomputeTransform();
		base.EnterTree();
	}

	public override void ExitTree()
	{
		(Parent as UIField)?.QueueRecomputeTransform();
		base.ExitTree();
	}

	public Vector2 Constrain(Vector2 size, Vector2 parentSize)
	{
		if (_aspectRatio == 0 || !float.IsFinite(_aspectRatio)) return size;

		Vector2? maxSize = _scaleType switch
		{
			AspectRatioScaleTypeEnum.FitContainer => parentSize,
			AspectRatioScaleTypeEnum.FitMaxSize => size,
			_ => null
		};

		if (_dominantAxis == DominantAxisEnum.Width)
		{
			size.Y = size.X / _aspectRatio;
		}
		else
		{
			size.X = size.Y / _aspectRatio;
		}

		if (maxSize is Vector2 max && (max.X < size.X || max.Y < size.Y))
		{
			float subordinateAxis = 1 / _aspectRatio;
			float dominantAxis = 1;
			float higherAxis = Mathf.Max(dominantAxis, subordinateAxis);
			dominantAxis /= higherAxis;
			subordinateAxis /= higherAxis;

			Vector2 ratio = _dominantAxis == DominantAxisEnum.Width
				? new Vector2(dominantAxis, subordinateAxis)
				: new Vector2(subordinateAxis, dominantAxis);
			size = ratio * Mathf.Min(max.X, max.Y);
		}

		return size;
	}
}

[ScriptEnum]
public enum DominantAxisEnum
{
	Width = 0,
	Height = 1
}
[ScriptEnum]
public enum AspectRatioScaleTypeEnum
{
	FitContainer = 0,
	FitMaxSize = 1,
	NoLimit = 2
}
