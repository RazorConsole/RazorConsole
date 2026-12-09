// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Core.Vdom;

namespace RazorConsole.Core.Rendering;

/// <summary>
/// Sends events to the renderer. Like Blazor's browser side, it never waits for a handler's
/// <see cref="Task"/>: the returned task completes once the handler has started (its synchronous part ran
/// on the renderer's dispatcher), so input keeps flowing while an <c>async</c> handler awaits.
/// Events still reach the dispatcher one at a time, in arrival order. The handler id is resolved there, from the
/// current render, so an event never reaches a handler a newer render replaced.
/// </summary>
internal sealed class RendererEventDispatcher : IRenderEventDispatcher
{
    private readonly ConsoleRenderer _renderer;

    public RendererEventDispatcher(ConsoleRenderer renderer)
    {
        _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
    }

    public Task<bool> DispatchAsync(Func<VNode?, ulong?> resolveHandlerId, EventArgs eventArgs, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(resolveHandlerId);
        ArgumentNullException.ThrowIfNull(eventArgs);
        cancellationToken.ThrowIfCancellationRequested();

        // On the dispatcher (e.g. FocusAsync from OnAfterRenderAsync) a render batch may be in progress, and Blazor would apply its diffs again in a nested batch.
        return _renderer.Dispatcher.CheckAccess()
            ? DispatchAfterCurrentWorkAsync(resolveHandlerId, eventArgs)
            : _renderer.DispatchEventAsync(resolveHandlerId, eventArgs);
    }

    public Task InvokeAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        return _renderer.Dispatcher.CheckAccess()
            ? InvokeAfterCurrentWorkAsync(action)
            : _renderer.Dispatcher.InvokeAsync(action);
    }

    private async Task InvokeAfterCurrentWorkAsync(Action action)
    {
        await Task.Yield();
        await _renderer.Dispatcher.InvokeAsync(action).ConfigureAwait(false);
    }

    private async Task<bool> DispatchAfterCurrentWorkAsync(Func<VNode?, ulong?> resolveHandlerId, EventArgs eventArgs)
    {
        await Task.Yield();
        return await _renderer.DispatchEventAsync(resolveHandlerId, eventArgs).ConfigureAwait(false);
    }
}
