// Copyright (c) RazorConsole. All rights reserved.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace RazorConsole.Core.Rendering;

/// <summary>
/// Provides a simplified facade over Spectre.Console live display updates.
/// </summary>
internal sealed class ConsoleLiveDisplayContext : IDisposable, IAsyncDisposable, IObserver<ConsoleRenderer.RenderSnapshot>
{
    private readonly ILiveDisplayCanvas _canvas;
    private readonly Lock _sync = new();
    private readonly ConsoleRenderer _renderer;
    private bool _disposed;
    private int _scrollRepaintPending;
    private readonly Lock _repaintSync = new();
    private Task _repaints = Task.CompletedTask;
    private ConsoleRenderer.RenderSnapshot? _current;
    private readonly IDisposable? _snapshotSubscription;
    private readonly AnimationTicker _animationTicker;
    private readonly TerminalMonitor _terminalMonitor;

    internal ConsoleLiveDisplayContext(
        ILiveDisplayCanvas canvas,
        ConsoleRenderer renderer,
        TerminalMonitor terminalMonitor)
    {
        _canvas = canvas ?? throw new ArgumentNullException(nameof(canvas));
        _animationTicker = new AnimationTicker(_canvas.Refresh);
        _terminalMonitor = terminalMonitor;
        _terminalMonitor.OnResized += HandleTerminalResize;
        _renderer = renderer;
        if (renderer.ScrollRegistry is { } scrollRegistry)
        {
            scrollRegistry.RepaintRequested += HandleScrollRepaintRequested;
        }

        _canvas.Refreshed += OnFrameRefreshed;
        _snapshotSubscription = renderer.Subscribe(this);
    }

    /// <summary>
    /// Updates the live display with a render when its tree differs from the current one.
    /// </summary>
    /// <param name="view">The render to display.</param>
    /// <returns><see langword="true"/> when the view was updated; otherwise <see langword="false"/>.</returns>
    public bool UpdateView(ConsoleRenderer.RenderSnapshot view)
    {
        ArgumentNullException.ThrowIfNull(view.Source, nameof(view));
        return Show(view, always: false);
    }

    private bool Show(ConsoleRenderer.RenderSnapshot view, bool always)
    {
        lock (_sync)
        {
            if (IsOlderThanCurrent_NoLock(view))
            {
                return false;
            }

            // An unchanged tree keeps the current output; any change repaints the whole frame. Whether the tree changed
            // comes from the renderer, which learns it from Blazor's edits, so the trees are not compared here.
            var updated = always
                || _current is not { Root: { } previousRoot } previous
                || view.Root is not { } currentRoot
                || (view.TreeVersion > 0 && previous.TreeVersion > 0
                    ? view.TreeVersion != previous.TreeVersion
                    : !ReferenceEquals(previousRoot, currentRoot));
            if (updated)
            {
                _canvas.UpdateTarget(view.Source);
            }

            _current = view;
            UpdateAnimations(view);
            return updated;
        }
    }

    /// <summary>
    /// Replaces the live display target with a custom source.
    /// </summary>
    /// <param name="source">The source to display.</param>
    public void UpdateSource(FrameSource? source)
    {
        _canvas.UpdateTarget(source);
        lock (_sync)
        {
            _current = null;
            _animationTicker.Update(null);
        }
    }

    // Scroll state changed outside a Blazor render: relayout and repaint through the same path as a resize.
    // Requests arriving while one is pending are coalesced.
    private void HandleScrollRepaintRequested()
    {
        if (_disposed || Interlocked.Exchange(ref _scrollRepaintPending, 1) == 1)
        {
            return;
        }

        QueueRepaint(() => Volatile.Write(ref _scrollRepaintPending, 0));
    }

    // Raised on the terminal monitor's thread, which does not wait for the repaint, so it never waits for a busy dispatcher.
    private void HandleTerminalResize()
        => QueueRepaint();

    // Repaints run one at a time in request order, each with the snapshot current when it starts, so an earlier repaint
    // never replaces the frame of a later one. WhenIdleAsync waits for the last one queued. Each runs on the thread pool,
    // off the requester's stack, so a request raised during input handling or layout never re-enters the renderer.
    private void QueueRepaint(Action? starting = null)
    {
        lock (_repaintSync)
        {
            var previous = _repaints;
            _repaints = Task.Run(async () =>
            {
                try
                {
                    await previous.ConfigureAwait(false);
                }
                catch
                {
                    // That repaint's own failure was reported to whoever waited for it; this one still runs.
                }

                starting?.Invoke();
                if (!_disposed)
                {
                    await RepaintAsync().ConfigureAwait(false);
                }
            });
        }
    }

    private async Task RepaintAsync()
    {
        try
        {
            var snapshot = await _renderer.RefreshSnapshotAsync().ConfigureAwait(false);
            if (snapshot.Source is null)
            {
                // Nothing to lay out yet: repaint what is there, as when the refresh fails.
                _canvas.Refresh();
                return;
            }

            Present(snapshot);
        }
        catch
        {
            _canvas.Refresh();
        }
    }

    /// <summary>
    /// Shows <paramref name="snapshot"/> even when its tree is the same as the current view's, for a change that the tree
    /// does not show: a resize, a scroll, or a focus move that a frame must record. A snapshot from an earlier render
    /// than the current view is ignored, as is one with nothing to paint.
    /// </summary>
    internal void Present(ConsoleRenderer.RenderSnapshot snapshot)
    {
        if (snapshot.Source is not null)
        {
            Show(snapshot, always: true);
        }
    }

    // Render notifications and refreshed snapshots (resize, scroll, headless captures) reach this context on different
    // threads, so an earlier render can arrive after a later one; it must never replace it. A source that does not
    // come from a render (sequence 0) is always taken.
    private bool IsOlderThanCurrent_NoLock(ConsoleRenderer.RenderSnapshot view)
        => view.Source!.RenderSequence > 0
            && _current?.Source is { } current
            && view.Source.RenderSequence < current.RenderSequence;

    /// <summary>
    /// Returns a task that completes once the frames requested so far, including the repaints queued for terminal
    /// resizes and scroll changes, have been written to the console.
    /// </summary>
    public async Task WhenIdleAsync(CancellationToken cancellationToken = default)
    {
        Task repaints;
        lock (_repaintSync)
        {
            repaints = _repaints;
        }

        await repaints.WaitAsync(cancellationToken).ConfigureAwait(false);
        await _canvas.WhenIdleAsync(cancellationToken).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (!BeginDispose())
        {
            return;
        }

        if (_canvas is IDisposable disposableCanvas)
        {
            disposableCanvas.Dispose();
        }
    }

    /// <summary>
    /// Stops the sources of new frames, then waits for the canvas to finish the frame it is writing before it
    /// restores the terminal.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (!BeginDispose())
        {
            return;
        }

        if (_canvas is IAsyncDisposable asyncDisposableCanvas)
        {
            await asyncDisposableCanvas.DisposeAsync().ConfigureAwait(false);
        }
        else if (_canvas is IDisposable disposableCanvas)
        {
            disposableCanvas.Dispose();
        }
    }

    private bool BeginDispose()
    {
        if (_disposed)
        {
            return false;
        }

        _disposed = true;
        _canvas.Refreshed -= OnFrameRefreshed;
        _animationTicker.Dispose();
        _terminalMonitor.OnResized -= HandleTerminalResize;
        if (_renderer.ScrollRegistry is { } scrollRegistry)
        {
            scrollRegistry.RepaintRequested -= HandleScrollRepaintRequested;
        }

        _snapshotSubscription?.Dispose();
        return true;
    }

    internal static ConsoleLiveDisplayContext CreateForTesting(ILiveDisplayCanvas canvas)
        => new(canvas, CreateTestRenderer(), new TerminalMonitor());

    private static ConsoleRenderer CreateTestRenderer()
    {
        var services = new ServiceCollection();
        RazorConsoleServiceCollectionExtensions.AddRazorConsoleServices(services);
        var serviceProvider = services.BuildServiceProvider();
        return new ConsoleRenderer(serviceProvider, NullLoggerFactory.Instance);
    }

    public void OnCompleted()
    {
    }

    public void OnError(Exception error)
    {
    }

    void IObserver<ConsoleRenderer.RenderSnapshot>.OnNext(ConsoleRenderer.RenderSnapshot value)
    {
        try
        {
            if (value.Source is not null)
            {
                UpdateView(value);
            }
        }
        catch
        {
            // skip rendering errors from background updates
        }
    }

    // A render's animated content is found when its tree is laid out, which happens when the frame loop paints it, so
    // its animations start with its first frame (OnFrameRefreshed). Until then the current animations keep running.
    private void UpdateAnimations(ConsoleRenderer.RenderSnapshot view)
    {
        if (view.Source is VdomFrameSource source)
        {
            if (source.CurrentLayout is { } layout)
            {
                _animationTicker.Update(layout.AnimatedRenderables);
            }

            return;
        }

        _animationTicker.Update(view.AnimatedRenderables);
    }

    // On the frame loop, after a frame was presented.
    private void OnFrameRefreshed()
    {
        lock (_sync)
        {
            if (!_disposed && _current is { } view)
            {
                UpdateAnimations(view);
            }
        }
    }

    /// <summary>
    /// Gets the interval the shared animation timer runs at, or <see langword="null"/> when no animation is on screen.
    /// </summary>
    internal TimeSpan? AnimationInterval => _animationTicker.Interval;

    internal interface ILiveDisplayCanvas
    {
        /// <summary>
        /// Requests a frame painted from <paramref name="source"/>. Must not block or throw for write errors.
        /// </summary>
        void UpdateTarget(FrameSource? source);

        /// <summary>
        /// Requests a frame of the current target, best effort. Must not block or throw: a refresh that arrives while
        /// a write is in progress is folded into a write that follows it.
        /// </summary>
        void Refresh();

        /// <summary>
        /// Returns a task that completes once every frame requested before the call has been written, or has failed.
        /// </summary>
        Task WhenIdleAsync(CancellationToken cancellationToken = default);

        event Action? Refreshed;
    }
}
