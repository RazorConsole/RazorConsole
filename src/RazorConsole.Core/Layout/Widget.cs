// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Core.Vdom;

namespace RazorConsole.Core.Layout;

public abstract class Widget
{
    private static readonly IReadOnlyDictionary<string, string?> EmptyAttributes =
        new Dictionary<string, string?>(StringComparer.Ordinal);

    protected Widget(
        string vnodeId,
        string? key = null,
        IReadOnlyDictionary<string, string?>? attributes = null,
        IReadOnlyList<Widget>? children = null,
        int zIndex = 0)
    {
        VNodeId = vnodeId ?? throw new ArgumentNullException(nameof(vnodeId));
        Key = string.IsNullOrWhiteSpace(key) ? null : key;
        Attributes = attributes ?? EmptyAttributes;
        Children = children ?? Array.Empty<Widget>();
        ZIndex = zIndex;
    }

    public string VNodeId { get; }

    public string? Key { get; private set; }

    public IReadOnlyDictionary<string, string?> Attributes { get; private set; }

    public IReadOnlyList<Widget> Children { get; private set; }

    public int ZIndex { get; private set; }

    public LayoutSize DesiredSize { get; private set; }

    public LayoutRect Bounds { get; private set; }

    // Layout attributes are read on every measure, arrange and paint of every widget, so they are resolved once,
    // on first use, into bit flags instead of being looked up and compared as strings each time.
    private const int FlagsResolved = 1;
    private const int FlagAbsolute = 2;
    private const int FlagCentered = 4;
    private const int FlagExpand = 8;
    private const int FlagFillWidth = 16;
    private const int FlagFillHeight = 32;

    private int _flags;
    private bool _measureValid;
    private bool _arrangeValid;
    private bool _arrangeSkippable;
    private BoxConstraints _measuredConstraints;
    private LayoutSize? _measuredDocument;
    private IReadOnlyList<Widget>? _flowChildren;
    private IReadOnlyList<Widget>? _paintOrderChildren;

    /// <summary>Gets a value indicating whether the widget was not updated since it was last measured.</summary>
    internal bool IsMeasureValid => _measureValid;

    /// <summary>Gets a value indicating whether the last layout found no absolute widget or viewport below this one.</summary>
    internal bool HasPlainSubtree => _arrangeSkippable;

    internal bool IsAbsolutePositioned => (Flags & FlagAbsolute) != 0;

    /// <summary>Gets a value indicating whether the widget has <c>data-expand</c> set.</summary>
    internal bool IsExpand => (Flags & FlagExpand) != 0;

    /// <summary>Gets a value indicating whether the widget has <c>data-fill-width</c> set.</summary>
    internal bool IsFillWidth => (Flags & FlagFillWidth) != 0;

    /// <summary>Gets a value indicating whether the widget has <c>data-fill-height</c> set.</summary>
    internal bool IsFillHeight => (Flags & FlagFillHeight) != 0;

    /// <summary>Gets the children that take part in the normal flow, i.e. the ones that are not absolutely positioned.</summary>
    internal IReadOnlyList<Widget> FlowChildren => _flowChildren ??= ResolveFlowChildren();

    /// <summary>Gets the children in paint order: lowest <see cref="ZIndex"/> first, ties in tree order.</summary>
    internal IReadOnlyList<Widget> PaintOrderChildren => _paintOrderChildren ??= ResolvePaintOrderChildren();

    private bool IsCentered => (Flags & FlagCentered) != 0;

    private int Flags => _flags != 0 ? _flags : ResolveFlags();

    public LayoutSize Measure(LayoutContext context, BoxConstraints constraints)
    {
        if (context is null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        if (IsAbsolutePositioned && context.DocumentSize is { } document)
        {
            // Absolute elements are laid out against the document, not the parent's remaining space.
            var left = TryGetIntAttribute("left");
            var right = TryGetIntAttribute("right");
            var availableWidth = Math.Max(0, document.Width - (left ?? 0) - (right ?? 0));
            constraints = new BoxConstraints(0, availableWidth, 0, document.Height);
        }

        // Only the last call is cached: measuring also sets state in the widget and its children that arrange reads.
        if (context.UseCache
            && _measureValid
            && _measuredConstraints == constraints
            && _measuredDocument == context.DocumentSize)
        {
            return DesiredSize;
        }

        // Invalid until it completes: a layout that throws leaves the widget half updated.
        _measureValid = false;
        _arrangeValid = false;
        DesiredSize = MeasureCore(context, constraints);
        _measureValid = true;
        _measuredConstraints = constraints;
        _measuredDocument = context.DocumentSize;
        return DesiredSize;
    }

    public void Arrange(LayoutContext context, LayoutRect bounds)
    {
        if (context is null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        if (IsAbsolutePositioned && context.DocumentSize is { } document)
        {
            bounds = ResolveAbsoluteBounds(context, document);
            var previousOrigin = context.AbsoluteOrigin;
            context.AbsoluteOrigin = new LayoutPoint(bounds.X, bounds.Y);
            Bounds = bounds;
            ArrangeCore(context, bounds);
            context.AbsoluteOrigin = previousOrigin;
            return;
        }

        if (context.UseCache && _arrangeValid && _arrangeSkippable && Bounds == bounds)
        {
            return;
        }

        _arrangeValid = false;
        Bounds = bounds;
        ArrangeCore(context, bounds);
        _arrangeValid = true;
        _arrangeSkippable = context.UseCache && CanSkipArrange();
    }

    /// <summary>
    /// Forgets the last arrange of this widget and everything below it, for a parent that does not arrange its children
    /// this time: a widget is kept between layouts, and so would the place it had.
    /// </summary>
    internal virtual void ResetArrange()
    {
        Bounds = LayoutRect.Empty;
        _arrangeValid = false;
        _arrangeSkippable = false;
        foreach (var child in Children)
        {
            child.ResetArrange();
        }
    }

    // A viewport reports to the scroll registry and an absolute widget depends on the document, so neither they nor
    // their ancestors are ever skipped.
    private bool CanSkipArrange()
    {
        if (this is ScrollViewportWidget)
        {
            return false;
        }

        var children = Children;
        for (var i = 0; i < children.Count; i++)
        {
            if (!children[i]._arrangeSkippable || children[i].IsAbsolutePositioned)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Takes over the properties of <paramref name="next"/>, a new translation of the same node, so the widget keeps its
    /// identity. Returns <see langword="false"/> when this widget cannot be updated in place.
    /// </summary>
    internal bool TryUpdate(Widget next)
    {
        if (next.GetType() != GetType() || !string.Equals(next.VNodeId, VNodeId, StringComparison.Ordinal) || !TryCopyFrom(next))
        {
            return false;
        }

        Key = next.Key;
        Attributes = next.Attributes;
        Children = next.Children;
        ZIndex = next.ZIndex;
        _flags = 0;
        _flowChildren = null;
        _paintOrderChildren = null;
        _measureValid = false;
        _arrangeValid = false;
        _arrangeSkippable = false;
        return true;
    }

    private protected virtual bool TryCopyFrom(Widget next) => false;

    // For a new parent of an unchanged child, before it is laid out.
    private protected void ReplaceChild(Widget child) => Children = [child];

    public void Paint(PaintContext context)
    {
        if (context is null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        if (IsAbsolutePositioned && context.TryDeferOverlay(this))
        {
            return;
        }

        // A collapsed widget paints nothing, and neither does its subtree unless an absolute widget hides in it.
        if (Bounds.IsEmpty && HasPlainSubtree)
        {
            return;
        }

        // Skip widgets that lie entirely outside the current clip (e.g. rows scrolled out of a viewport).
        if (!Bounds.IsEmpty && !context.Canvas.IsVisible(Bounds))
        {
            return;
        }

        PaintCore(context);
    }

    internal void PaintOverlay(PaintContext context)
        => PaintCore(context);

    public virtual LayoutBox CreateLayoutBox()
    {
        var children = Children;
        var boxes = new LayoutBox[children.Count];
        for (var i = 0; i < boxes.Length; i++)
        {
            boxes[i] = children[i].CreateLayoutBox();
        }

        return new LayoutBox(VNodeId, Bounds, ZIndex, boxes);
    }

    private int ResolveFlags()
    {
        var flags = FlagsResolved;
        if (Attributes.Count > 0)
        {
            flags |= IsAttributeSet("position", "absolute") ? FlagAbsolute : 0;
            flags |= IsAttributeSet("data-centered", "true") ? FlagCentered : 0;
            flags |= IsAttributeSet("data-expand", "true") ? FlagExpand : 0;
            flags |= IsAttributeSet("data-fill-width", "true") ? FlagFillWidth : 0;
            flags |= IsAttributeSet("data-fill-height", "true") ? FlagFillHeight : 0;
        }

        _flags = flags;
        return flags;
    }

    private bool IsAttributeSet(string name, string expected)
        => Attributes.TryGetValue(name, out var value)
            && string.Equals(value, expected, StringComparison.OrdinalIgnoreCase);

    private IReadOnlyList<Widget> ResolveFlowChildren()
    {
        var children = Children;
        var absolute = 0;
        for (var i = 0; i < children.Count; i++)
        {
            if (children[i].IsAbsolutePositioned)
            {
                absolute++;
            }
        }

        if (absolute == 0)
        {
            return children;
        }

        var flow = new Widget[children.Count - absolute];
        var next = 0;
        for (var i = 0; i < children.Count; i++)
        {
            if (!children[i].IsAbsolutePositioned)
            {
                flow[next++] = children[i];
            }
        }

        return flow;
    }

    private IReadOnlyList<Widget> ResolvePaintOrderChildren()
    {
        var children = Children;
        var sorted = true;
        for (var i = 1; i < children.Count; i++)
        {
            if (children[i].ZIndex < children[i - 1].ZIndex)
            {
                sorted = false;
                break;
            }
        }

        if (sorted)
        {
            return children;
        }

        // Insertion sort is stable, which keeps ties in tree order like OrderBy did.
        var ordered = new Widget[children.Count];
        for (var i = 0; i < ordered.Length; i++)
        {
            var child = children[i];
            var j = i - 1;
            while (j >= 0 && ordered[j].ZIndex > child.ZIndex)
            {
                ordered[j + 1] = ordered[j];
                j--;
            }

            ordered[j + 1] = child;
        }

        return ordered;
    }

    private LayoutRect ResolveAbsoluteBounds(LayoutContext context, LayoutSize document)
    {
        var left = TryGetIntAttribute("left");
        var top = TryGetIntAttribute("top");
        var right = TryGetIntAttribute("right");
        var bottom = TryGetIntAttribute("bottom");
        var origin = context.AbsoluteOrigin;
        var width = Math.Min(DesiredSize.Width, Math.Max(0, document.Width - (left ?? 0)));
        var height = DesiredSize.Height;

        // top/left are offsets from the document root or nearest absolute ancestor;
        // bottom/right are always measured from the document edges.
        if (IsCentered)
        {
            return new LayoutRect(
                Math.Max(0, (document.Width - width) / 2),
                Math.Max(0, (document.Height - height) / 2),
                width,
                height);
        }

        var x = left.HasValue
            ? origin.X + left.Value
            : right.HasValue
                ? Math.Max(0, document.Width - right.Value - width)
                : origin.X;
        var y = top.HasValue
            ? origin.Y + top.Value
            : bottom.HasValue
                ? Math.Max(0, document.Height - bottom.Value - height)
                : origin.Y;

        return new LayoutRect(x, y, width, height);
    }

    private int? TryGetIntAttribute(string name)
        => Attributes.TryGetValue(name, out var raw) && int.TryParse(raw, out var value) ? value : null;

    protected abstract LayoutSize MeasureCore(LayoutContext context, BoxConstraints constraints);

    protected abstract void ArrangeCore(LayoutContext context, LayoutRect bounds);

    protected abstract void PaintCore(PaintContext context);
}

public sealed class LayoutContext
{
    public LayoutContext(int renderVersion = 0)
    {
        RenderVersion = renderVersion;
    }

    public int RenderVersion { get; }

    internal LayoutSize? DocumentSize { get; set; }

    internal bool UseCache { get; init; }

    /// <summary>
    /// Where scroll containers get their offset when the layout must not touch the live scroll state, or
    /// <see langword="null"/> when they report to it.
    /// </summary>
    internal FrozenScroll? FrozenScroll { get; init; }

    internal LayoutPoint AbsoluteOrigin { get; set; }
}

public sealed class PaintContext
{
    private readonly List<Widget> _overlays = [];

    public PaintContext(TerminalCanvas canvas)
    {
        Canvas = canvas ?? throw new ArgumentNullException(nameof(canvas));
    }

    public TerminalCanvas Canvas { get; }

    internal bool DeferAbsolute { get; init; }

    internal bool TryDeferOverlay(Widget widget)
    {
        if (!DeferAbsolute)
        {
            return false;
        }

        _overlays.Add(widget);
        return true;
    }

    internal void PaintOverlays()
    {
        // Lowest z-index first; ties keep tree order. Overlays nested in an overlay are queued while it paints.
        while (_overlays.Count > 0)
        {
            var next = 0;
            for (var i = 1; i < _overlays.Count; i++)
            {
                if (_overlays[i].ZIndex < _overlays[next].ZIndex)
                {
                    next = i;
                }
            }

            var widget = _overlays[next];
            _overlays.RemoveAt(next);
            widget.PaintOverlay(this);
        }
    }
}

public sealed record LayoutBox(
    string VNodeId,
    LayoutRect Bounds,
    int ZIndex,
    IReadOnlyList<LayoutBox> Children)
{
    /// <summary>Gets the clip inherited from the nearest scroll viewport ancestor, or <see langword="null"/> when unclipped.</summary>
    public LayoutRect? Clip { get; init; }

    /// <summary>Gets the scrollbar of a scroll container that can be clicked and dragged, or <see langword="null"/>.</summary>
    public ScrollLayoutInfo? Scroll { get; init; }

    /// <summary>Gets <see cref="Bounds"/> limited by <see cref="Clip"/>; empty when scrolled out of view.</summary>
    public LayoutRect VisibleBounds => Clip is { } clip ? Bounds.Intersect(clip) : Bounds;

    public VNodeLayoutInfo ToLayoutInfo(bool isVisible, int renderVersion)
        => new(
            VNodeId,
            Bounds.Y,
            Bounds.X,
            Right: null,
            Bottom: null,
            Bounds.Width,
            Bounds.Height,
            ZIndex,
            IsCentered: false)
        {
            VisibleBounds = VisibleBounds,
            Scroll = Scroll,
        };
}
