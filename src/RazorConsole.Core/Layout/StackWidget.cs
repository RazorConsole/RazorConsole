// Copyright (c) RazorConsole. All rights reserved.

namespace RazorConsole.Core.Layout;

public sealed class StackWidget : Widget
{
    public StackWidget(
        string vnodeId,
        IReadOnlyList<Widget> children,
        int gap = 0,
        bool expand = false,
        string? key = null,
        IReadOnlyDictionary<string, string?>? attributes = null,
        int zIndex = 0)
        : base(vnodeId, key, attributes, children, zIndex)
    {
        if (gap < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(gap), "Gap cannot be negative.");
        }

        Gap = gap;
        Expand = expand;
    }

    public int Gap { get; private set; }

    public bool Expand { get; private set; }

    /// <summary>Clears its bounds before painting, so overlays hide what lies beneath.</summary>
    internal bool Opaque { get; set; }

    /// <summary>
    /// Returns whether <paramref name="other"/> arranges the same widgets the same way, none of them updated since it
    /// was measured, so this widget and its measured size stand for it.
    /// </summary>
    internal bool HasSameContent(StackWidget other)
        => string.Equals(VNodeId, other.VNodeId, StringComparison.Ordinal)
            && ReferenceEquals(Attributes, other.Attributes)
            && ZIndex == other.ZIndex
            && Gap == other.Gap
            && Expand == other.Expand
            && Opaque == other.Opaque
            && Children.SequenceEqual(other.Children, ReferenceEqualityComparer.Instance)
            && Children.All(child => child.IsMeasureValid);

    private protected override bool TryCopyFrom(Widget next)
    {
        var other = (StackWidget)next;
        Gap = other.Gap;
        Expand = other.Expand;
        Opaque = other.Opaque;
        return true;
    }

    protected override LayoutSize MeasureCore(LayoutContext context, BoxConstraints constraints)
    {
        if (Children.Count == 0)
        {
            return constraints.Constrain(LayoutSize.Empty);
        }

        var width = 0;
        var height = 0;
        var childConstraints = new BoxConstraints(0, constraints.MaxWidth, 0, constraints.MaxHeight);
        var flowIndex = 0;

        for (var i = 0; i < Children.Count; i++)
        {
            var childSize = Children[i].Measure(context, childConstraints);
            if (Children[i].IsAbsolutePositioned)
            {
                continue;
            }

            width = Math.Max(width, childSize.Width);
            height += childSize.Height;

            if (flowIndex > 0)
            {
                height += Gap;
            }

            flowIndex++;
        }

        return constraints.Constrain(new LayoutSize(width, Expand ? constraints.ResolveFillHeight(0, height) : height));
    }

    protected override void ArrangeCore(LayoutContext context, LayoutRect bounds)
    {
        var flowChildren = FlowChildren;
        var expandingCount = 0;
        var fixedHeight = 0;
        for (var i = 0; i < flowChildren.Count; i++)
        {
            if (flowChildren[i].IsExpand)
            {
                expandingCount++;
            }
            else
            {
                fixedHeight += flowChildren[i].DesiredSize.Height;
            }
        }

        var totalGaps = Math.Max(0, flowChildren.Count - 1) * Gap;
        var remainingHeight = Math.Max(0, bounds.Height - fixedHeight - totalGaps);
        var expandHeight = expandingCount == 0 ? 0 : remainingHeight / expandingCount;
        var expandRemainder = expandingCount == 0 ? 0 : remainingHeight % expandingCount;
        var y = bounds.Y;
        for (var i = 0; i < Children.Count; i++)
        {
            var child = Children[i];
            if (child.IsAbsolutePositioned)
            {
                child.Arrange(context, bounds);
                continue;
            }

            var expands = child.IsExpand;
            var allocatedHeight = expands
                ? expandHeight + (expandRemainder-- > 0 ? 1 : 0)
                : child.DesiredSize.Height;
            var childHeight = Math.Min(allocatedHeight, Math.Max(0, bounds.Bottom - y));
            var childWidth = expands ? bounds.Width : Math.Min(child.DesiredSize.Width, bounds.Width);
            child.Arrange(context, new LayoutRect(bounds.X, y, childWidth, childHeight));
            y += childHeight + Gap;
        }
    }

    protected override void PaintCore(PaintContext context)
    {
        if (Opaque)
        {
            context.Canvas.Fill(Bounds, ' ');
        }

        var ordered = PaintOrderChildren;
        for (var i = 0; i < ordered.Count; i++)
        {
            ordered[i].Paint(context);
        }
    }
}
