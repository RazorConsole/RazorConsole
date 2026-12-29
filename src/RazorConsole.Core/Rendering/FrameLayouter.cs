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

    /// <summary>Lays out <paramref name="root"/>, the tree of the render <paramref name="renderSequence"/>.</summary>
    public FrameLayout Layout(VNode root, long renderSequence)
    {
        ArgumentNullException.ThrowIfNull(root);
        lock (_sync)
        {
            // Taken before laying out: a scroll change that layout itself makes leaves the key stale, so the next paint
            // lays out once more and settles.
            var key = CurrentKey();
            translationContext.ReuseWidgets = true;

            // An older render is about to update the shared widgets: read the layout on screen out of them first.
            if (renderSequence != 0 && renderSequence < _appliedSequence)
            {
                layoutAccessor?.Materialize();
            }

            translationContext.ClearAnimatedRenderables();
            scrollStateRegistry?.BeginLayoutPass();

            var widgetRoot = translationContext.Translate(root);
            var size = layoutEngine.MeasureAndArrange(widgetRoot, ViewportConstraints(), renderVersion: 0, useCache: translationContext.CanReuseWidgets);
            var generation = Interlocked.Increment(ref _layoutCount);

            // The index walks the whole tree. With shared widgets it is built when something asks for it, and only
            // until a later layout updates the widgets.
            var shared = translationContext.CanReuseWidgets;
            LayoutIndex? index = null;
            LayoutIndex? ReadIndex()
            {
                lock (_sync)
                {
                    if (index is null && (!shared || generation == _layoutCount))
                    {
                        var result = LayoutEngine.CreateResult(widgetRoot, size);
                        index = new LayoutIndex(result.EnumerateLayoutInfos(), result.EnumerateLayoutParentIds());
                    }

                    return index;
                }
            }

            if (!shared)
            {
                ReadIndex();
            }

            var layout = new FrameLayout(
                key,
                widgetRoot,
                size,
                ReadIndex,
                translationContext.AnimatedRenderables.ToArray())
            {
                Generation = generation,
            };

            // A render without a sequence (tests) always applies; an older render never replaces a newer one.
            var applied = renderSequence == 0 || renderSequence >= _appliedSequence;
            if (applied)
            {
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
            }

            return layout;
        }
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
    Func<LayoutIndex?> ReadIndex,
    IReadOnlyCollection<IAnimatedConsoleRenderable> AnimatedRenderables)
{
    public IReadOnlyCollection<VNodeLayoutInfo>? Layouts => ReadIndex()?.Layouts;

    public IReadOnlyDictionary<string, string?>? LayoutParents => ReadIndex()?.Parents;

    /// <summary>The number of the layout pass that made this layout.</summary>
    public int Generation { get; init; }
}
