// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Core.Vdom;

namespace RazorConsole.Core.Focus;

internal interface IFocusEventDispatcher
{
    /// <summary>
    /// Dispatches to the handler that <paramref name="resolveHandlerId"/> picks from the root of the current render.
    /// </summary>
    /// <returns><see langword="false"/> when it picked none.</returns>
    Task<bool> DispatchAsync(Func<VNode?, ulong?> resolveHandlerId, EventArgs eventArgs, CancellationToken cancellationToken);
}
