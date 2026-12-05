// Copyright (c) RazorConsole. All rights reserved.

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RazorConsole.Core.Extensions;

namespace RazorConsole.Core.Input;

/// <summary>
/// The input of a real console: it reads keys and mouse reports from <see cref="IConsoleInput"/> and posts them as
/// events, grouping keys that are available together the way pastes have always been detected.
/// </summary>
/// <remarks>
/// A console that does not decode terminal sequences itself (input read through <see cref="Console.ReadKey(bool)"/>)
/// still gets SGR mouse reports decoded here when mouse events are enabled. A partial mouse report is never posted as
/// keys, so it cannot leak into a text input.
/// <para>
/// When the console goes away (<see cref="IOException"/> or <see cref="InvalidOperationException"/>), the input ends.
/// Any other failure is logged and reading resumes after 200 ms, so one bad read never stops the app's input.
/// </para>
/// </remarks>
internal sealed class ConsoleTerminalInput(
    IConsoleInput console,
    ConsoleAppOptions? options = null,
    ILogger<ConsoleTerminalInput>? logger = null) : ITerminalInput
{
    private readonly ILogger _logger = logger ?? NullLogger<ConsoleTerminalInput>.Instance;

    private bool MouseEnabled => options?.ConsoleLiveDisplayOptions.EnableMouseEvents == true;

    public async Task RunAsync(Action<TerminalInputEvent> post, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(post);
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await ReadUntilFailureAsync(post, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException)
            {
                // The console went away (closed, or input redirected and ended): this input ends.
                return;
            }
            catch (Exception ex)
            {
                _logger.LogTransientKeyboardInputFailure(ex);
                try
                {
                    await Task.Delay(200, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    private async Task ReadUntilFailureAsync(Action<TerminalInputEvent> post, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            if (console.TryReadMouse(out var mouse))
            {
                post(new MouseInputEvent(mouse));
                continue;
            }

            if (!console.KeyAvailable)
            {
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
                continue;
            }

            var key = console.ReadKey(intercept: true);
            if (!console.DecodesTerminalSequences && MouseEnabled
                && (key.KeyChar == '\u001b' || (key.KeyChar == '[' && key.Modifiers.HasFlag(ConsoleModifiers.Alt))))
            {
                await ReadEscapeAsync(key, post, cancellationToken).ConfigureAwait(false);
                continue;
            }

            post(TerminalInputEvents.Group(key, () => console.KeyAvailable, () => console.ReadKey(intercept: true)));
        }
    }

    private async Task ReadEscapeAsync(ConsoleKeyInfo first, Action<TerminalInputEvent> post, CancellationToken cancellationToken)
    {
        var pending = new List<ConsoleKeyInfo> { first };
        var sequence = first.KeyChar == '[' ? "\u001b[" : "\u001b";
        var deadline = Environment.TickCount64 + 100;
        while (Environment.TickCount64 < deadline && sequence.Length < 64)
        {
            if (!console.KeyAvailable)
            {
                await Task.Delay(1, cancellationToken).ConfigureAwait(false);
                continue;
            }

            var next = console.ReadKey(true);
            pending.Add(next);
            sequence += next.KeyChar;
            if (!"\u001b[<".StartsWith(sequence, StringComparison.Ordinal) && !sequence.StartsWith("\u001b[<", StringComparison.Ordinal))
            {
                break;
            }

            if (sequence.Length > 3 && next.KeyChar is 'M' or 'm')
            {
                if (SgrMouseParser.TryParse(sequence, out var mouse))
                {
                    post(new MouseInputEvent(mouse));
                }

                return;
            }
        }

        // Never insert a partial mouse packet into the focused text input.
        if (sequence.StartsWith("\u001b[<", StringComparison.Ordinal))
        {
            return;
        }

        // Each key of an escape sequence that is not a mouse report is a key press of its own, as before.
        foreach (var key in pending)
        {
            post(new KeyInputEvent(key));
        }
    }
}
