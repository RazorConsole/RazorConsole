// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Core.Renderables;

namespace RazorConsole.Core.Layout;

public sealed class FlexWidget : Widget
{
    public FlexWidget(
        string vnodeId,
        IReadOnlyList<Widget> children,
        FlexDirection direction = FlexDirection.Row,
        FlexJustify justify = FlexJustify.Start,
        FlexAlign align = FlexAlign.Start,
        FlexWrap wrap = FlexWrap.NoWrap,
        int gap = 0,
        bool expand = false,
        bool fillWidth = false,
        bool fillHeight = false,
        int? width = null,
        int? height = null,
        string? key = null,
        IReadOnlyDictionary<string, string?>? attributes = null,
        int zIndex = 0)
        : base(vnodeId, key, attributes, children, zIndex)
    {
        if (gap < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(gap), "Gap cannot be negative.");
        }

        if (width is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Width must be positive when specified.");
        }

        if (height is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height), "Height must be positive when specified.");
        }

        Direction = direction;
        Justify = justify;
        Align = align;
        Wrap = wrap;
        Gap = gap;
        Expand = expand;
        FillWidth = fillWidth || (expand && direction == FlexDirection.Row);
        FillHeight = fillHeight || (expand && direction == FlexDirection.Column);
        Width = width;
        Height = height;
    }

    public FlexDirection Direction { get; private set; }

    public FlexJustify Justify { get; private set; }

    public FlexAlign Align { get; private set; }

    public FlexWrap Wrap { get; private set; }

    public int Gap { get; private set; }

    public bool Expand { get; private set; }

    public bool FillWidth { get; private set; }

    public bool FillHeight { get; private set; }

    public int? Width { get; private set; }

    public int? Height { get; private set; }

    private protected override bool TryCopyFrom(Widget next)
    {
        var other = (FlexWidget)next;
        Direction = other.Direction;
        Justify = other.Justify;
        Align = other.Align;
        Wrap = other.Wrap;
        Gap = other.Gap;
        Expand = other.Expand;
        FillWidth = other.FillWidth;
        FillHeight = other.FillHeight;
        Width = other.Width;
        Height = other.Height;
        return true;
    }

    protected override LayoutSize MeasureCore(LayoutContext context, BoxConstraints constraints)
    {
        if (Children.Count == 0)
        {
            return constraints.Constrain(LayoutSize.Empty);
        }

        var flowChildren = FlowChildren;
        // Children are measured in the space they are arranged in, so content that wraps does so in both passes.
        var childConstraints = new BoxConstraints(
            0,
            Math.Min(Width ?? constraints.MaxWidth, constraints.MaxWidth),
            0,
            Math.Min(Height ?? constraints.MaxHeight, constraints.MaxHeight));
        var width = 0;
        var height = 0;

        for (var i = 0; i < Children.Count; i++)
        {
            var child = Children[i];
            var childSize = child.Measure(context, childConstraints);
            if (child.IsAbsolutePositioned)
            {
                continue;
            }

            if (Direction == FlexDirection.Row)
            {
                width += childSize.Width;
                height = Math.Max(height, childSize.Height);
            }
            else
            {
                width = Math.Max(width, childSize.Width);
                height += childSize.Height;
            }
        }

        var totalGap = Math.Max(0, flowChildren.Count - 1) * Gap;
        if (WrapsRows)
        {
            // Break lines at the width ArrangeRow will get: a fixed Width larger than the constraint is
            // clamped, so measuring at the unclamped width would report fewer lines than are arranged.
            var lines = PartitionRowLines(flowChildren, Math.Min(Width ?? constraints.MaxWidth, constraints.MaxWidth));
            width = 0;
            height = 0;
            foreach (var line in lines)
            {
                width = Math.Max(width, MeasureLineWidth(line));
                height += MaxDesiredHeight(line);
            }
        }
        else if (Direction == FlexDirection.Row)
        {
            width += totalGap;
        }
        else
        {
            height += totalGap;
        }

        width = Width ?? (FillWidth ? constraints.MaxWidth : width);
        height = Height ?? (FillHeight ? constraints.ResolveFillHeight(0, height) : height);

        return constraints.Constrain(new LayoutSize(width, height));
    }

    protected override void ArrangeCore(LayoutContext context, LayoutRect bounds)
    {
        if (Direction == FlexDirection.Row)
        {
            ArrangeRow(context, bounds);
        }
        else
        {
            ArrangeColumn(context, bounds);
        }
    }

    protected override void PaintCore(PaintContext context)
    {
        var ordered = PaintOrderChildren;
        for (var i = 0; i < ordered.Count; i++)
        {
            ordered[i].Paint(context);
        }
    }

    private void ArrangeRow(LayoutContext context, LayoutRect bounds)
    {
        for (var i = 0; i < Children.Count; i++)
        {
            if (Children[i].IsAbsolutePositioned)
            {
                Children[i].Arrange(context, bounds);
            }
        }

        var flowChildren = FlowChildren;
        if (!WrapsRows)
        {
            ArrangeRowLine(context, flowChildren, bounds);
            return;
        }

        var y = bounds.Y;
        foreach (var line in PartitionRowLines(flowChildren, bounds.Width))
        {
            var lineHeight = Math.Min(MaxDesiredHeight(line), Math.Max(0, bounds.Bottom - y));
            ArrangeRowLine(context, line, new LayoutRect(bounds.X, y, bounds.Width, lineHeight));
            y += lineHeight;
        }
    }

    private void ArrangeRowLine(LayoutContext context, IReadOnlyList<Widget> line, LayoutRect bounds)
    {
        var mainSizes = ResolveMainSizes(line, bounds.Width, horizontal: true);
        var occupiedWidth = Sum(mainSizes) + Math.Max(0, line.Count - 1) * Gap;
        var x = bounds.X + ResolveJustifyOffset(bounds.Width, occupiedWidth);
        var spacing = ResolveGap(line.Count, bounds.Width, occupiedWidth);

        for (var i = 0; i < line.Count; i++)
        {
            var child = line[i];
            var childWidth = Math.Min(mainSizes[i], Math.Max(0, bounds.Right - x));
            var childHeight = FillsCrossAxis(child) || Align == FlexAlign.Stretch ? bounds.Height : Math.Min(child.DesiredSize.Height, bounds.Height);
            var y = bounds.Y + ResolveCrossOffset(bounds.Height, childHeight);
            child.Arrange(context, new LayoutRect(x, y, childWidth, childHeight));
            x += childWidth + spacing;
        }
    }

    private bool WrapsRows => Direction == FlexDirection.Row && Wrap == FlexWrap.Wrap;

    // Greedy line breaking, like FlexBox: an item moves to a new line when it no longer fits after the gap.
    private List<Widget[]> PartitionRowLines(IReadOnlyList<Widget> flowChildren, int availableWidth)
    {
        var lines = new List<Widget[]>();
        var current = new List<Widget>();
        var currentWidth = 0;
        foreach (var child in flowChildren)
        {
            var itemWidth = child.DesiredSize.Width;
            var gapBefore = current.Count > 0 ? Gap : 0;
            if (current.Count > 0 && currentWidth + gapBefore + itemWidth > availableWidth)
            {
                lines.Add([.. current]);
                current.Clear();
                currentWidth = 0;
                gapBefore = 0;
            }

            current.Add(child);
            currentWidth += gapBefore + itemWidth;
        }

        if (current.Count > 0 || lines.Count == 0)
        {
            lines.Add([.. current]);
        }

        return lines;
    }

    private int MeasureLineWidth(Widget[] line)
    {
        var width = 0;
        foreach (var child in line)
        {
            width += child.DesiredSize.Width;
        }

        return width + Math.Max(0, line.Length - 1) * Gap;
    }

    private static int MaxDesiredHeight(IReadOnlyList<Widget> line)
    {
        var height = 0;
        for (var i = 0; i < line.Count; i++)
        {
            height = Math.Max(height, line[i].DesiredSize.Height);
        }

        return height;
    }

    private static int Sum(int[] values)
    {
        var total = 0;
        foreach (var value in values)
        {
            total += value;
        }

        return total;
    }

    private void ArrangeColumn(LayoutContext context, LayoutRect bounds)
    {
        var flowChildren = FlowChildren;
        var mainSizes = ResolveMainSizes(flowChildren, bounds.Height, horizontal: false);
        var occupiedHeight = Sum(mainSizes) + Math.Max(0, flowChildren.Count - 1) * Gap;
        var y = bounds.Y + ResolveJustifyOffset(bounds.Height, occupiedHeight);
        var spacing = ResolveGap(flowChildren.Count, bounds.Height, occupiedHeight);
        var flowIndex = 0;

        for (var i = 0; i < Children.Count; i++)
        {
            var child = Children[i];
            if (child.IsAbsolutePositioned)
            {
                child.Arrange(context, bounds);
                continue;
            }

            var childHeight = Math.Min(mainSizes[flowIndex++], Math.Max(0, bounds.Bottom - y));
            var childWidth = FillsCrossAxis(child) || Align == FlexAlign.Stretch ? bounds.Width : Math.Min(child.DesiredSize.Width, bounds.Width);
            var x = bounds.X + ResolveCrossOffset(bounds.Width, childWidth);
            child.Arrange(context, new LayoutRect(x, y, childWidth, childHeight));
            y += childHeight + spacing;
        }
    }

    private int[] ResolveMainSizes(IReadOnlyList<Widget> children, int availableMainSize, bool horizontal)
    {
        var expandingCount = 0;
        var fixedSize = 0;
        for (var i = 0; i < children.Count; i++)
        {
            if (FillsMainAxis(children[i]))
            {
                expandingCount++;
            }
            else
            {
                fixedSize += DesiredMainSize(children[i], horizontal);
            }
        }

        var totalGap = Math.Max(0, children.Count - 1) * Gap;
        var remainingSize = Math.Max(0, availableMainSize - fixedSize - totalGap);
        var expandSize = expandingCount == 0 ? 0 : remainingSize / expandingCount;
        var expandRemainder = expandingCount == 0 ? 0 : remainingSize % expandingCount;

        var sizes = new int[children.Count];
        for (var i = 0; i < sizes.Length; i++)
        {
            sizes[i] = FillsMainAxis(children[i])
                ? expandSize + (expandRemainder-- > 0 ? 1 : 0)
                : DesiredMainSize(children[i], horizontal);
        }

        return sizes;
    }

    private static int DesiredMainSize(Widget child, bool horizontal)
        => horizontal ? child.DesiredSize.Width : child.DesiredSize.Height;

    private int ResolveJustifyOffset(int available, int occupied)
        => Justify switch
        {
            FlexJustify.Center => Math.Max(0, (available - occupied) / 2),
            FlexJustify.End => Math.Max(0, available - occupied),
            _ => 0,
        };

    private int ResolveGap(int childCount, int available, int occupied)
    {
        if (childCount <= 1)
        {
            return Gap;
        }

        return Justify switch
        {
            FlexJustify.SpaceBetween => Gap + Math.Max(0, available - occupied) / (childCount - 1),
            FlexJustify.SpaceAround => Gap + Math.Max(0, available - occupied) / childCount,
            FlexJustify.SpaceEvenly => Gap + Math.Max(0, available - occupied) / (childCount + 1),
            _ => Gap,
        };
    }

    private int ResolveCrossOffset(int available, int childSize)
        => Align switch
        {
            FlexAlign.Center => Math.Max(0, (available - childSize) / 2),
            FlexAlign.End => Math.Max(0, available - childSize),
            _ => 0,
        };

    private bool FillsMainAxis(Widget child)
        => Direction == FlexDirection.Row
            ? child.IsExpand || child.IsFillWidth
            : child.IsExpand || child.IsFillHeight;

    private bool FillsCrossAxis(Widget child)
        => Direction == FlexDirection.Row
            ? child.IsFillHeight
            : child.IsExpand || child.IsFillWidth;
}
