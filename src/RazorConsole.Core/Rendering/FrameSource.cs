// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Core.Layout;
using RazorConsole.Core.Vdom;

namespace RazorConsole.Core.Rendering;

/// <summary>
/// What a render snapshot hands to the frame loop: a laid-out view that can be painted into cells any number of times.
/// </summary>
/// <remarks>
/// The frame loop paints the current source for every frame it writes, so a repaint without a new render (animations,
/// scrolling) paints the same source again and picks up state that changed since, such as a spinner's frame.
/// </remarks>
internal abstract class FrameSource
{
    /// <summary>
    /// The sequence of the render snapshot this source was laid out for, or 0 when it does not come from a render (as
    /// in tests). A higher value is a later render.
    /// </summary>
    public long RenderSequence { get; init; }

    /// <summary>The tree this source was laid out from, or <see langword="null"/> when it does not come from a render.</summary>
    public VNode? Root { get; init; }

    /// <summary>The layout of every node of <see cref="Root"/>, or <see langword="null"/> when it does not come from a render.</summary>
    public virtual IReadOnlyCollection<VNodeLayoutInfo>? Layouts { get; init; }

    /// <summary>The layout parent of every node of <see cref="Root"/>, when the source has it.</summary>
    public virtual IReadOnlyDictionary<string, string?>? LayoutParents => null;

    /// <summary>Paints the view into a new canvas.</summary>
    public abstract TerminalCanvas Paint();
}

/// <summary>
/// A laid-out widget tree, painted at the size it was laid out for.
/// </summary>
internal sealed class WidgetFrameSource(Widget root, LayoutSize size) : FrameSource
{
    private readonly Widget _root = root ?? throw new ArgumentNullException(nameof(root));

    public LayoutSize Size { get; } = size;

    public override TerminalCanvas Paint()
    {
        var canvas = new TerminalCanvas(Size.Width, Size.Height);
        var context = new PaintContext(canvas) { DeferAbsolute = true };
        _root.Paint(context);
        context.PaintOverlays();
        return canvas;
    }
}

/// <summary>
/// A rendered tree that is laid out when it is painted: the source a render snapshot carries.
/// </summary>
/// <remarks>
/// The frame loop paints only the newest source, so a render that a later one replaced before it was painted is never
/// laid out. The layout is kept and painted again for repaints (animations), and made again when the terminal size or
/// the scroll state changed since. Reading <see cref="Layouts"/> lays the tree out if it was not yet, unless a newer
/// render was already laid out: then it reads the layout this tree was shown with, or none.
/// </remarks>
internal sealed class VdomFrameSource : FrameSource
{
    private readonly FrameLayouter _layouter;
    private readonly Lock _sync = new();
    private FrameLayout? _layout;

    public VdomFrameSource(VNode root, long renderSequence, FrameLayouter layouter)
    {
        Root = root ?? throw new ArgumentNullException(nameof(root));
        RenderSequence = renderSequence;
        _layouter = layouter ?? throw new ArgumentNullException(nameof(layouter));
    }

    /// <summary>The last layout of this tree, or <see langword="null"/> before it was first painted; never lays out.</summary>
    public FrameLayout? CurrentLayout
    {
        get
        {
            lock (_sync)
            {
                return _layout;
            }
        }
    }

    public override IReadOnlyCollection<VNodeLayoutInfo>? Layouts
    {
        get => EnsureLayout(forPaint: false)?.Layouts;
        init => throw new NotSupportedException("The layout of a rendered tree comes from laying it out.");
    }

    public override IReadOnlyDictionary<string, string?>? LayoutParents => EnsureLayout(forPaint: false)?.LayoutParents;

    public override TerminalCanvas Paint()
    {
        lock (_sync)
        {
            lock (_layouter.WidgetLock)
            {
                // Another render's layout updated the shared widgets since this one was made.
                if (_layout is not null && _layout.Generation != _layouter.LayoutCount)
                {
                    _layout = null;
                }

                return Paint(EnsureLayout(forPaint: true)!);
            }
        }
    }

    private static TerminalCanvas Paint(FrameLayout layout)
    {
        var canvas = new TerminalCanvas(layout.Size.Width, layout.Size.Height);
        var context = new PaintContext(canvas) { DeferAbsolute = true };
        layout.Root.Paint(context);
        context.PaintOverlays();
        return canvas;
    }

    private FrameLayout? EnsureLayout(bool forPaint)
    {
        lock (_sync)
        {
            if (_layout is not null && _layout.Key == _layouter.CurrentKey())
            {
                return _layout;
            }

            // A layout writes the shared scroll state, so a tree that a newer render already replaced on screen is not
            // laid out again just to be read (diagnostics holding an older frame): it keeps the layout it was shown
            // with, or has none. The frame loop only paints the newest source.
            if (!forPaint && RenderSequence != 0 && RenderSequence < _layouter.AppliedSequence)
            {
                return _layout;
            }

            _layout = _layouter.Layout(Root!, RenderSequence);
            return _layout;
        }
    }
}
