// Copyright (c) RazorConsole. All rights reserved.

using Microsoft.Extensions.Hosting;
using RazorConsole.Core.Input;
using RazorConsole.Core.Rendering;

namespace CustomTerminal;

/// <summary>
/// A terminal backend for places without a terminal, such as CI logs or a pipe: it prints the screen as plain text
/// whenever its text changes, and reads input a line at a time.
/// </summary>
/// <remarks>
/// The characters of a typed line arrive together, a tab is the Tab key, and the end of the line is Enter. When the
/// input ends (a pipe is closed), the app stops.
/// </remarks>
internal sealed class PlainTextTerminal(IHostApplicationLifetime lifetime) : ITerminal, ITerminalInput, ITerminalActions
{
    private string? _lastScreen;

    public TerminalSize Size { get; } = new(60, 14);

    // The size never changes.
    public event Action<TerminalSize>? Resized
    {
        add { }
        remove { }
    }

    // Every screen is printed below the last one, so the last one stays.
    public bool KeepsLastFrameAfterDispose => true;

    public ITerminalInput Input => this;

    public ITerminalActions Actions => this;

    public ValueTask PresentAsync(TerminalFrame frame, CancellationToken cancellationToken = default)
    {
        var lines = Enumerable.Range(0, frame.Height).Select(row => frame.GetLine(row).TrimEnd());
        var screen = string.Join(Environment.NewLine, lines).TrimEnd();

        // Repaints that look the same (a focus color, a spinner's color) print nothing.
        if (screen != _lastScreen)
        {
            _lastScreen = screen;
            Console.Out.WriteLine($"── frame {frame.Sequence} ──");
            Console.Out.WriteLine(screen);
        }

        return ValueTask.CompletedTask;
    }

    public async Task RunAsync(Action<TerminalInputEvent> post, CancellationToken cancellationToken)
    {
        try
        {
            while (await Console.In.ReadLineAsync(cancellationToken) is { } line)
            {
                // Keys that arrive together: a run of text is typed into the focused input at once.
                if (line.Length > 0)
                {
                    post(new KeyBatchInputEvent(line.Select(ToKey).ToList()));
                }

                post(new KeyInputEvent(new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false)));
            }

            // The input ended: give the last keys a moment to show, then stop.
            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
            lifetime.StopApplication();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    public void Copy(string text) => Console.Out.WriteLine($"[copied] {text}");

    public void OpenLink(string link) => Console.Out.WriteLine($"[link] {link}");

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static ConsoleKeyInfo ToKey(char character)
        => character switch
        {
            '\t' => new ConsoleKeyInfo('\t', ConsoleKey.Tab, false, false, false),
            ' ' => new ConsoleKeyInfo(' ', ConsoleKey.Spacebar, false, false, false),
            >= 'a' and <= 'z' => new ConsoleKeyInfo(character, ConsoleKey.A + (character - 'a'), false, false, false),
            >= 'A' and <= 'Z' => new ConsoleKeyInfo(character, ConsoleKey.A + (character - 'A'), shift: true, false, false),
            >= '0' and <= '9' => new ConsoleKeyInfo(character, ConsoleKey.D0 + (character - '0'), false, false, false),
            _ => new ConsoleKeyInfo(character, default, false, false, false),
        };
}
