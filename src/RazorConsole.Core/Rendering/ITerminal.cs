// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Core.Input;

namespace RazorConsole.Core.Rendering;

/// <summary>
/// A terminal backend: shows the frames an app paints, reports the terminal's size, and is where the app's input comes
/// from.
/// </summary>
/// <remarks>
/// <para>
/// RazorConsole lays the app out for <see cref="Size"/>, paints every frame into a <see cref="TerminalFrame"/>, and
/// hands it to <see cref="PresentAsync"/>. How the cells reach the screen is up to the backend: the console backend
/// writes ANSI, and a backend may as well draw them in a window, send them over a network, or record them.
/// </para>
/// <para>
/// Only the frame loop calls <see cref="PresentAsync"/>, one call at a time, so an implementation needs no locking of
/// its own. It disposes the terminal after the frame loop stopped, so <see cref="IAsyncDisposable.DisposeAsync"/>
/// never overlaps <see cref="PresentAsync"/>. <see cref="IAsyncDisposable.DisposeAsync"/> may be called more than once
/// (by the frame loop and by the service provider that created the terminal) and must do its work only once.
/// </para>
/// <para>
/// <c>UseRazorConsole</c> registers the console backend. To use another one, register it as a singleton after
/// <c>UseRazorConsole</c>: <c>services.AddSingleton&lt;ITerminal, MyTerminal&gt;()</c>.
/// </para>
/// </remarks>
public interface ITerminal : IAsyncDisposable
{
    /// <summary>The size of the terminal. The app is laid out for it.</summary>
    TerminalSize Size { get; }

    /// <summary>
    /// Raised with the new size after the terminal was resized; the app is laid out again. May be raised on any thread.
    /// </summary>
    event Action<TerminalSize>? Resized;

    /// <summary>
    /// Whether the last presented frame stays visible after the terminal is disposed. When it does not (an alternate
    /// screen buffer is restored, for example), a frame requested while the app shuts down is not presented.
    /// </summary>
    bool KeepsLastFrameAfterDispose { get; }

    /// <summary>
    /// Where the terminal's keys and mouse events come from, or <see cref="ITerminalInput.None"/> for a terminal that
    /// has no input of its own (input can still be sent from code).
    /// </summary>
    ITerminalInput Input { get; }

    /// <summary>What the app asks the terminal to do: copy to the clipboard, open a link.</summary>
    ITerminalActions Actions { get; }

    /// <summary>
    /// Shows <paramref name="frame"/>, which holds every cell of the screen. The frame never changes, so the terminal
    /// may keep it to compare the next frame with. The returned task completes once the frame was handed to the output;
    /// a slow output slows the frame loop down, and frames requested meanwhile are merged into one.
    /// </summary>
    /// <remarks>
    /// A terminal that fails to present a frame throws. The failure is logged, and the frame loop goes on with the
    /// next frame, which the terminal must then show in full: it cannot tell how much of the failed frame reached the
    /// output.
    /// </remarks>
    ValueTask PresentAsync(TerminalFrame frame, CancellationToken cancellationToken = default);
}
