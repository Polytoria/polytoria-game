using Polytoria.Attributes;

namespace Polytoria.Datamodel;

[Instantiable]
public partial class UIAspectRatioRestraint : Instance
{
	private UIField? oldParent = null;

	[Editable, ScriptProperty]
	public DominantAxisEnum DominantAxis
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
			UpdateParentSize();
		}
	} = default;

	[Editable, ScriptProperty]
	public AspectRatioScaleTypeEnum ScaleType
	{
		get;
		set
		{
			field = value;
			OnPropertyChanged();
			UpdateParentSize();
		}
	} = default;

	[Editable, ScriptProperty]
	public float AspectRatio
	{
		get;
		set
		{
			if (value == field) return;
			field = value;
			UpdateParentSize();
		}
	} = 1;

	private void UpdateParentSize()
	{
		if (Parent is not UIField field || field.NodeControl == null) return;
		field.RecomputeTransform();
	}

	public override void EnterTree()
	{
		UpdateParentSize();
		if (oldParent == null && Parent is UIField parentField)
		{
			oldParent = parentField;
		}
		base.EnterTree();
	}


	public override void PostReparent()
	{
		if (oldParent is UIField field && field.NodeControl != null)
		{
			field.RecomputeTransform();
		}
		if (oldParent is UIField parentField)
		{
			oldParent = parentField;
		}
		base.PostReparent();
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
