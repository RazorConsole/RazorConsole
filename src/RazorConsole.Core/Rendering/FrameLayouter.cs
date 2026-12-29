// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Core.Layout;
using RazorConsole.Core.Rendering.ComponentMarkup;
using RazorConsole.Core.Vdom;

namespace RazorConsole.Core.Rendering;

/// <summary>
/// Translates a rendered tree into widgets and lays them out for the terminal. It runs when a frame is painted, so only
/// the renders that reach the screen are laid out, not every render.
/// </summary>
/// <remarks>
/// One layout runs at a time: translation and layout share the translation context and the scroll state. A layout of a
/// render at least as new as the last applied one becomes what <see cref="IVNodeLayoutAccessor"/> reports, so input is
/// hit-tested against the layout on screen.
/// </remarks>
internal sealed class FrameLayouter(
    WidgetTranslationContext translationContext,
    LayoutEngine layoutEngine,
    TerminalMonitor? terminalMonitor = null,
    ScrollStateRegistry? scrollStateRegistry = null,
    VNodeLayoutAccessor? layoutAccessor = null)
{
    private readonly Lock _sync = new();
    private long _appliedSequence;
    private int _layoutCount;
    private long _generation;

    /// <summary>Held while shared widgets are laid out or painted: a later layout updates them in place.</summary>
    public Lock WidgetLock => _sync;

    /// <summary>Raised after a layout became what <see cref="IVNodeLayoutAccessor"/> reports, on the thread that laid out.</summary>
    public event Action? LayoutApplied;

    /// <summary>How many layouts ran, for tests and benchmarks.</summary>
    public int LayoutCount => Volatile.Read(ref _layoutCount);

    /// <summary>The sequence of the newest render whose layout was applied, or 0 before any.</summary>
    public long AppliedSequence
    {
        get
        {
            lock (_sync)
            {
                return _appliedSequence;
            }
        }
    }

    /// <summary>
    /// What a layout depends on besides the tree: the viewport and the scroll state set from outside layout. A layout
    /// made for another key is out of date.
    /// </summary>
    public LayoutKey CurrentKey()
    {
        var viewport = ViewportConstraints();
        return new LayoutKey(viewport.MaxWidth, viewport.MaxHeight, scrollStateRegistry?.Version ?? 0);
    }

    /// <summary>
    /// Gets a value indicating whether a later layout updated the widgets of <paramref name="layout"/>, so they can no
    /// longer be painted for it. Read under <see cref="WidgetLock"/>.
    /// </summary>
    public bool IsStale(FrameLayout layout) => layout.Generation is { } generation && generation != _generation;

    /// <summary>
    /// Lays out <paramref name="root"/>, the tree of the render <paramref name="renderSequence"/>. A render older than
    /// the applied one is laid out apart, at the offsets of <paramref name="previous"/>, its last layout.
    /// </summary>
    public FrameLayout Layout(VNode root, long renderSequence, FrameLayout? previous = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        lock (_sync)
        {
            // Taken before laying out: a scroll change that layout itself makes leaves the key stale, so the next paint
            // lays out once more and settles.
            var key = CurrentKey();
            var constraints = ViewportConstraints();
            if (renderSequence != 0 && renderSequence < _appliedSequence)
            {
                Interlocked.Increment(ref _layoutCount);
                return LayoutApart(root, key, constraints, previous?.ScrollTops);
            }

            // Counted before the shared widgets are touched, so nobody reads the previous layout out of them from here
            // on, also when this layout fails half way.
            var generation = ++_generation;
            translationContext.ReuseWidgets = true;
            var shared = translationContext.CanReuseWidgets;
            translationContext.ClearAnimatedRenderables();
            scrollStateRegistry?.BeginLayoutPass();

            var widgetRoot = translationContext.Translate(root);
            var size = layoutEngine.MeasureAndArrange(widgetRoot, constraints, renderVersion: 0, useCache: shared);
            var scrollTops = scrollStateRegistry?.GetPassTops();
            Interlocked.Increment(ref _layoutCount);

            // The index walks the whole tree. With shared widgets it is built when something asks for it: out of them
            // while they still show this layout, otherwise out of a layout made apart for the same size and offsets.
            LayoutIndex? index = null;
            LayoutIndex ReadIndex()
            {
                lock (_sync)
                {
                    return index ??= !shared || generation == _generation
                        ? CreateIndex(widgetRoot, size)
                        : LayoutApart(root, key, constraints, scrollTops).ReadIndex();
                }
            }

            if (!shared)
            {
                ReadIndex();
            }

            var layout = new FrameLayout(key, widgetRoot, size, ReadIndex, translationContext.AnimatedRenderables.ToArray())
            {
                Generation = shared ? generation : null,
                ScrollTops = scrollTops,
            };

            // A render without a sequence (tests) always applies.
            _appliedSequence = Math.Max(_appliedSequence, renderSequence);
            if (shared)
            {
                layoutAccessor?.UpdateDeferred(root, _sync, ReadIndex);
            }
            else
            {
                layoutAccessor?.UpdateSnapshot(root, layout.Layouts, layout.LayoutParents);
            }

            LayoutApplied?.Invoke();
            return layout;
        }
    }

    // Uses widgets of its own and leaves the live scroll state alone, so the layout on screen does not notice.
    private FrameLayout LayoutApart(VNode root, LayoutKey key, BoxConstraints constraints, IReadOnlyDictionary<string, int>? scrollTops)
    {
        var context = translationContext.CreateApart();
        var widgetRoot = context.Translate(root);
        var size = layoutEngine.MeasureAndArrange(
            widgetRoot, constraints, renderVersion: 0, useCache: false, new FrozenScroll(scrollStateRegistry, scrollTops));
        var index = new Lazy<LayoutIndex>(() => CreateIndex(widgetRoot, size));
        return new FrameLayout(key, widgetRoot, size, () => index.Value, context.AnimatedRenderables.ToArray())
        {
            ScrollTops = scrollTops,
        };
    }

    private static LayoutIndex CreateIndex(Widget root, LayoutSize size)
    {
        var result = LayoutEngine.CreateResult(root, size);
        return new LayoutIndex(result.EnumerateLayoutInfos(), result.EnumerateLayoutParentIds());
    }

    private BoxConstraints ViewportConstraints()
    {
        const int fallbackWidth = 80;
        const int fallbackHeight = 1000;
        var width = terminalMonitor?.Width > 0 ? terminalMonitor.Width : fallbackWidth;
        var height = terminalMonitor?.Height > 0 ? terminalMonitor.Height : fallbackHeight;
        return new BoxConstraints(0, width, 0, height);
    }
}

/// <summary>What a layout was made for: the viewport size and the scroll state version.</summary>
internal readonly record struct LayoutKey(int Width, int Height, long ScrollVersion);

/// <summary>The layout of every node of a laid-out tree, and the layout parent of each.</summary>
internal sealed record LayoutIndex(
    IReadOnlyCollection<VNodeLayoutInfo> Layouts,
    IReadOnlyDictionary<string, string?> Parents);

/// <summary>One layout of a rendered tree: the laid-out widgets and the layout of every node.</summary>
internal sealed record FrameLayout(
    LayoutKey Key,
    Widget Root,
    LayoutSize Size,
    Func<LayoutIndex> ReadIndex,
    IReadOnlyCollection<IAnimatedConsoleRenderable> AnimatedRenderables)
{
    public IReadOnlyCollection<VNodeLayoutInfo> Layouts => ReadIndex().Layouts;

    public IReadOnlyDictionary<string, string?> LayoutParents => ReadIndex().Parents;

    /// <summary>The layout pass that made this layout, or <see langword="null"/> when no later one updates its widgets.</summary>
    public long? Generation { get; init; }

    /// <summary>The offsets this layout applied, by scroll id.</summary>
    public IReadOnlyDictionary<string, int>? ScrollTops { get; init; }
}
