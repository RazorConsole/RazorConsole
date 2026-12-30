// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Cli.DevUi;
using RazorConsole.Core.Diagnostics.Protocol;

namespace RazorConsole.Cli.Dev;

/// <summary>
/// The real terminal, without anything between it and the app.
/// </summary>
internal interface IRawTerminal
{
    (int Width, int Height) Size { get; }

    /// <summary>
    /// Waits for input: an empty string after <paramref name="timeout"/>, <see langword="null"/> when there will be no
    /// more.
    /// </summary>
    Task<string?> ReadAsync(TimeSpan timeout, CancellationToken cancellationToken);

    void Write(string text);
}

/// <summary>
/// Hands the terminal to the session's app until the escape key is pressed.
/// </summary>
internal static class PassThrough
{
    private static readonly TimeSpan ReadInterval = TimeSpan.FromMilliseconds(100);

    // How long the second press of the escape key may take.
    private static readonly TimeSpan SecondPress = TimeSpan.FromMilliseconds(400);

    private const string ResetApp = "\u001bc";
    private const string AlternateScreen = "\u001b[?1049h";

    // Everything an app may have changed, one by one: a full reset would also clear the scrollback of the user's shell.
    private const string ResetModes = "\u001b[?1;6;1000;1002;1003;1004;1006;2004;2026l\u001b[?7h\u001b[4l\u001b>\u001b(B\u001b[r\u001b[0m\u001b[?25h";

    private const string Enter = "\u001b[22;0t" + AlternateScreen;
    private const string Leave = ResetModes + "\u001b[?1049l\u001b[23;0t";

    /// <param name="terminal">The real terminal, in raw mode.</param>
    /// <param name="screen">The app's terminal.</param>
    /// <param name="escape">The key that ends this. Pressed twice, it goes to the app once.</param>
    /// <param name="resized">Called with the real terminal's size, at the start and when it changes.</param>
    /// <param name="cancellationToken">Ends this as the escape key does.</param>
    public static async Task RunAsync(IRawTerminal terminal, IAppScreen screen, EscapeKey escape, Action<int, int> resized, CancellationToken cancellationToken)
    {
        using var leave = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        terminal.Write(Enter);
        try
        {
            var output = ShowAsync(terminal, screen, resized, leave.Token);
            var input = SendAsync(terminal, screen, escape, leave.Token);
            var first = await Task.WhenAny(output, input).ConfigureAwait(false);
            await leave.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(output, input).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (first.IsFaulted && first.Exception.InnerException is not DiagnosticsProtocolException)
            {
                await first.ConfigureAwait(false);
            }

            // Otherwise the session or its host is gone. The dev console finds out by itself and says so.
        }
        finally
        {
            terminal.Write(Leave);
        }
    }

    private static async Task ShowAsync(IRawTerminal terminal, IAppScreen screen, Action<int, int> resized, CancellationToken cancellationToken)
    {
        (int Width, int Height) size = default;
        var filter = new PassThroughFilter();
        MirrorState? state = null;
        while (true)
        {
            if (terminal.Size != size)
            {
                size = terminal.Size;
                resized(size.Width, size.Height);
            }

            (state, var message) = await screen.NextAsync(state, cancellationToken).ConfigureAwait(false);
            switch (message)
            {
                case { Type: "screen", Data: { } data }:
                    filter = new PassThroughFilter();
                    data = data[(data.StartsWith(ResetApp, StringComparison.Ordinal) ? ResetApp.Length : 0)..];
                    terminal.Write(ResetModes + "\u001b[2J" + data[(data.StartsWith(AlternateScreen, StringComparison.Ordinal) ? AlternateScreen.Length : 0)..]);
                    break;

                case { Type: "output", Data: { } data }:
                    var (text, redraw) = filter.Filter(data);
                    terminal.Write(text);
                    if (redraw)
                    {
                        state = null;
                    }

                    break;

                case not null:
                    return;
            }
        }
    }

    private static async Task SendAsync(IRawTerminal terminal, IAppScreen screen, EscapeKey escape, CancellationToken cancellationToken)
    {
        var escaped = false;
        while (await terminal.ReadAsync(escaped ? SecondPress : ReadInterval, cancellationToken).ConfigureAwait(false) is { } input)
        {
            if (escaped)
            {
                if (input.Length == 0 || input[0] != escape.Character)
                {
                    return;
                }

                await TrySendAsync(input[..1], screen, cancellationToken).ConfigureAwait(false);
                input = input[1..];
                escaped = false;
            }

            while (input.IndexOf(escape.Character, StringComparison.Ordinal) is var index and >= 0)
            {
                var literal = index + 1 < input.Length && input[index + 1] == escape.Character;
                await TrySendAsync(input[..(literal ? index + 1 : index)], screen, cancellationToken).ConfigureAwait(false);
                if (!literal && index + 1 < input.Length)
                {
                    return;
                }

                escaped = !literal;
                input = input[(literal ? index + 2 : index + 1)..];
            }

            await TrySendAsync(input, screen, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task TrySendAsync(string input, IAppScreen screen, CancellationToken cancellationToken)
    {
        if (input.Length == 0)
        {
            return;
        }

        try
        {
            await screen.SendAsync(input, cancellationToken).ConfigureAwait(false);
        }
        catch (DiagnosticsProtocolException ex) when (ex.Code != DiagnosticsErrorCodes.HostUnavailable)
        {
            // The app has exited or is being restarted: like keys pressed at a dead terminal, this input is lost.
        }
    }
}
