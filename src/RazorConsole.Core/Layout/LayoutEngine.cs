// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Core.Rendering;
using Spectre.Console.Rendering;

namespace RazorConsole.Core.Layout;

public sealed class LayoutEngine
{
    public LayoutResult Layout(Widget root, BoxConstraints constraints, int renderVersion = 0)
    {
        var size = MeasureAndArrange(root, constraints, renderVersion, useCache: false);
        return CreateResult(root, size, renderVersion);
    }

    /// <summary>Builds the layout boxes of an arranged tree. It walks the whole tree.</summary>
    internal static LayoutResult CreateResult(Widget root, LayoutSize size, int renderVersion = 0)
        => new(root, ApplyClips(root), size, renderVersion);

    internal LayoutSize MeasureAndArrange(Widget root, BoxConstraints constraints, int renderVersion, bool useCache, FrozenScroll? frozenScroll = null)
    {
        if (root is null)
        {
            throw new ArgumentNullException(nameof(root));
        }

        var context = new LayoutContext(renderVersion)
        {
            DocumentSize = new LayoutSize(constraints.MaxWidth, constraints.MaxHeight),
            UseCache = useCache,
            FrozenScroll = frozenScroll,
        };
        var desiredSize = root.Measure(context, constraints);
        var finalSize = constraints.Constrain(desiredSize);
        var rootBounds = new LayoutRect(0, 0, finalSize.Width, finalSize.Height);

        // bottom/right of absolute elements are relative to the document, which is as tall as the flow content.
        context.DocumentSize = new LayoutSize(constraints.MaxWidth, finalSize.Height);
        root.Arrange(context, rootBounds);

        return ExpandToAbsoluteChildren(root, finalSize, constraints.MaxWidth);
    }

    /// <summary>
    /// Builds the layout box tree and stamps every descendant of a scroll viewport with the viewport's clip.
    /// Absolutely positioned widgets paint as overlays, so they and their descendants are not clipped.
    /// </summary>
    private static LayoutBox ApplyClips(Widget root)
    {
        var viewports = new Dictionary<string, LayoutRect>(StringComparer.Ordinal);
        var absolute = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<Widget>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var widget = pending.Pop();
            if (widget is ScrollViewportWidget viewport)
            {
                viewports[viewport.VNodeId] = viewport.ClipBounds;
            }

            if (widget.IsAbsolutePositioned)
            {
                absolute.Add(widget.VNodeId);
            }

            foreach (var child in widget.Children)
            {
                pending.Push(child);
            }
        }

        var box = root.CreateLayoutBox();
        return viewports.Count == 0 ? box : Stamp(box, null, viewports, absolute);
    }

    private static LayoutBox Stamp(
        LayoutBox box,
        LayoutRect? inherited,
        Dictionary<string, LayoutRect> viewports,
        HashSet<string> absolute)
    {
        var clip = absolute.Contains(box.VNodeId) ? null : inherited;
        var childClip = viewports.TryGetValue(box.VNodeId, out var viewportBounds)
            ? clip is { } outer ? outer.Intersect(viewportBounds) : viewportBounds
            : clip;
        var children = new LayoutBox[box.Children.Count];
        for (var i = 0; i < children.Length; i++)
        {
            children[i] = Stamp(box.Children[i], childClip, viewports, absolute);
        }

        return box with { Clip = clip, Children = children };
    }

    private static LayoutSize ExpandToAbsoluteChildren(Widget root, LayoutSize size, int maxWidth)
    {
        var width = size.Width;
        var height = size.Height;
        var pending = new Stack<Widget>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var widget = pending.Pop();
            if (widget.IsAbsolutePositioned)
            {
                width = Math.Max(width, Math.Min(widget.Bounds.Right, maxWidth));
                height = Math.Max(height, widget.Bounds.Bottom);
            }
            else if (widget.HasPlainSubtree)
            {
                continue;
            }

            foreach (var child in widget.Children)
            {
                pending.Push(child);
            }
        }

        return new LayoutSize(width, height);
    }
}

public sealed record LayoutResult(Widget Root, LayoutBox RootBox, LayoutSize Size, int RenderVersion)
{
    public IReadOnlyList<LayoutBox> EnumerateLayoutBoxes()
    {
        var result = new List<LayoutBox>();
        AppendLayoutBoxes(RootBox, result);
        return result;
    }

    public IReadOnlyList<Vdom.VNodeLayoutInfo> EnumerateLayoutInfos()
        => EnumerateLayoutBoxes()
            .Select(box => box.ToLayoutInfo(isVisible: !box.Bounds.IsEmpty, RenderVersion))
            .ToArray();

    public IReadOnlyDictionary<string, string?> EnumerateLayoutParentIds()
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        AppendLayoutParentIds(RootBox, parentId: null, result);
        return result;
    }

    /// <summary>
    /// Returns a Spectre.Console renderable that paints the widgets again every time it is rendered.
    /// </summary>
    public IRenderable PaintToRenderable()
        => new FrameSourceRenderable(new WidgetFrameSource(Root, Size));

    internal FrameSource ToFrameSource()
        => new WidgetFrameSource(Root, Size);

    private static void AppendLayoutBoxes(LayoutBox box, List<LayoutBox> result)
    {
        result.Add(box);
        foreach (var child in box.Children)
        {
            AppendLayoutBoxes(child, result);
        }
    }

    private static void AppendLayoutParentIds(LayoutBox box, string? parentId, Dictionary<string, string?> result)
    {
        result[box.VNodeId] = parentId;
        foreach (var child in box.Children)
        {
            AppendLayoutParentIds(child, box.VNodeId, result);
        }
    }
}

/// <summary>
/// Adapts a <see cref="WidgetFrameSource"/> to Spectre.Console for <see cref="LayoutResult.PaintToRenderable"/>. It goes
/// with the other public <see cref="IRenderable"/> APIs, which are removed before 1.0.
/// </summary>
internal sealed class FrameSourceRenderable(WidgetFrameSource source) : IRenderable
{
    public Measurement Measure(RenderOptions options, int maxWidth)
    {
        var width = Math.Min(source.Size.Width, Math.Max(0, maxWidth));
        return new Measurement(width, width);
    }

    public IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
        => source.Paint().RenderSegments(maxWidth);
}
