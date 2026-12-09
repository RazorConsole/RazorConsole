// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Core.Vdom;

namespace RazorConsole.Core.Rendering;

/// <summary>
/// Sends an event to a handler of the current render. Keyboard, mouse and focus events all reach components this way.
/// </summary>
/// <remarks>
/// Callers name the node, not the handler id: the resolver picks the id from the root of the
/// render current when the event reaches the renderer's dispatcher, in the same work item that dispatches it, so an
/// event never goes to a handler that a newer render replaced.
/// </remarks>
internal interface IRenderEventDispatcher
{
    /// <summary>
    /// Dispatches <paramref name="eventArgs"/> to the handler that <paramref name="resolveHandlerId"/> picks from the root
    /// of the current render.
    /// </summary>
    /// <returns>
    /// A task that completes once the handler has started, with <see langword="false"/> when
    /// <paramref name="resolveHandlerId"/> picked none.
    /// </returns>
    Task<bool> DispatchAsync(Func<VNode?, ulong?> resolveHandlerId, EventArgs eventArgs, CancellationToken cancellationToken);
}
