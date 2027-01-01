// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Core.Diagnostics.Protocol;
using RazorConsole.Core.Rendering;
using Spectre.Console;

namespace RazorConsole.Core.Diagnostics;

/// <summary>
/// Shows one client what the app's terminal shows, as terminal output.
/// </summary>
/// <remarks>
/// It encodes the newest presented frame against the last one this client got, the way the real terminal is written, so
/// a slow client skips frames instead of falling behind.
/// </remarks>
internal sealed class DiagnosticsDisplay(DiagnosticsState state, ConsoleAppOptions options)
{
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(5);

    private readonly AnsiFrameEncoder _encoder = new(options.ConsoleLiveDisplayOptions.HideCursor);
    private long _shown;
    private (int Width, int Height) _size;

    public async Task<DisplayResult> NextAsync(DisplayParams parameters, CancellationToken cancellationToken)
    {
        var wait = TimeSpan.FromMilliseconds(Math.Clamp(parameters.WaitMs, 0, MaxWait.TotalMilliseconds));
        var mouse = options.ConsoleLiveDisplayOptions.EnableMouseEvents;
        var presented = await state.WaitForPresentedFrameAsync(_shown, wait, cancellationToken).ConfigureAwait(false);
        if (state.PresentedFrame is not { } frame)
        {
            return new DisplayResult(0, 0, mouse, Full: false);
        }

        // A frame is only as large as its content. A resize can come without a new frame, and then redraws the last one.
        var (width, height) = state.TerminalSize?.Invoke() ?? (frame.Width, frame.Height);
        var full = _shown == 0 || (width, height) != _size;
        if (presented == _shown && !full)
        {
            return new DisplayResult(width, height, mouse, Full: false);
        }

        (_shown, _size) = (presented, (width, height));
        var output = _encoder.Encode(frame, width, height, new AnsiOutputCapabilities(ColorSystem.TrueColor, Links: true));
        return new DisplayResult(width, height, mouse, full, output);
    }
}
