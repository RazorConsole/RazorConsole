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
internal sealed class RendererEventDispatcher(ConsoleRenderer renderer) : IRenderEventDispatcher
{
    public Task<bool> DispatchAsync(Func<VNode?, ulong?> resolveHandlerId, EventArgs eventArgs, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(resolveHandlerId);
        ArgumentNullException.ThrowIfNull(eventArgs);
        cancellationToken.ThrowIfCancellationRequested();
        return AfterCurrentWork(() => renderer.DispatchEventAsync(resolveHandlerId, eventArgs));
    }

    public Task InvokeAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return AfterCurrentWork(() => renderer.Dispatcher.InvokeAsync(() =>
        {
            action();
            return true;
        }));
    }

    // On the dispatcher (e.g. FocusAsync from OnAfterRenderAsync) a render batch may be in progress, and Blazor would
    // apply its diffs again in a nested batch: the work starts after the current work item.
    private Task<bool> AfterCurrentWork(Func<Task<bool>> start)
        => renderer.Dispatcher.CheckAccess() ? YieldThenAsync(start) : start();

    private static async Task<bool> YieldThenAsync(Func<Task<bool>> start)
    {
        await Task.Yield();
        return await start().ConfigureAwait(false);
    }
}
