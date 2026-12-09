// Copyright (c) RazorConsole. All rights reserved.

namespace RazorConsole.Core.Rendering;

/// <summary>
/// Keeps state that decisions are taken from (which element is focused, the Tab order) in step with the renderer.
/// Unlike an <see cref="IObserver{T}"/> of the renderer, which gets snapshots later, coalesced, on another thread,
/// a tracker is told about each snapshot on the renderer's dispatcher, in the work item that records it.
/// </summary>
/// <remarks>
/// Observers are for consumers that display frames; anything that decides or dispatches based on render state tracks.
/// <see cref="OnRender"/> runs inside a render batch: it must be quick, must not block on the dispatcher, and must not
/// dispatch events or render inline (a nested batch). Work like that is deferred until after the batch.
/// </remarks>
internal interface IRenderTracker
{
    /// <summary>
    /// Called on the renderer's dispatcher with each snapshot the renderer records, in order, and once with the current
    /// snapshot when tracking starts.
    /// </summary>
    void OnRender(ConsoleRenderer.RenderSnapshot snapshot);
}
