// Copyright (c) RazorConsole. All rights reserved.

using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using RazorConsole.Cli.Host;
using RazorConsole.Core.Diagnostics.Protocol;
using RazorConsole.Testing;

namespace RazorConsole.Cli.DevUi;

/// <summary>
/// One message of a mirrored terminal to the page.
/// </summary>
/// <param name="Type"><c>screen</c>: start over with this size and content. <c>output</c>: more output.
/// <c>unavailable</c>: the app cannot report its screen. <c>ended</c>: the session is gone.</param>
/// <param name="Cols">For <c>screen</c>: the width in columns.</param>
/// <param name="Rows">For <c>screen</c>: the height in rows.</param>
/// <param name="Data">For <c>screen</c> and <c>output</c>: terminal output.</param>
internal sealed record MirrorMessage(string Type, int? Cols = null, int? Rows = null, string? Data = null);

/// <summary>
/// How much of a session's output a mirror has shown.
/// </summary>
/// <param name="Output">The <see cref="OutputRing.Id"/> of the output; a restarted app has a new one.</param>
/// <param name="Width">The terminal's width.</param>
/// <param name="Height">The terminal's height.</param>
/// <param name="Position">The offset after the last byte shown.</param>
internal sealed record MirrorState(long Output, int Width, int Height, long Position);

/// <param name="Session">The session's name.</param>
/// <param name="After">The state of the last answer, or <see langword="null"/> to start with the screen.</param>
internal sealed record MirrorParams(string Session, MirrorState? After = null);

/// <param name="State">What to pass as <see cref="MirrorParams.After"/> next.</param>
/// <param name="Message">What to show, or <see langword="null"/> when nothing has changed yet.</param>
internal sealed record MirrorResult(MirrorState? State, MirrorMessage? Message);

/// <summary>
/// Shows a session's terminal on a socket and sends what comes back to the app as terminal input.
/// </summary>
/// <remarks>
/// A mirror starts with the screen as it is and continues with the raw output from exactly there. It starts over when the
/// two would no longer fit together: after a resize, after a restart, and when the page is so slow that output it has not
/// seen yet was dropped. The page never sets the size.
/// </remarks>
internal static class TerminalMirror
{
    // How soon a resize, a restart or the end of the session is noticed while the app writes nothing.
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan BoundaryInterval = TimeSpan.FromMilliseconds(5);
    private static readonly TimeSpan CloseLimit = TimeSpan.FromSeconds(1);
    private const int BoundaryAttempts = 20;
    private const string BrowserSource = "browser";
    private const int MaxOutputBytes = 256 * 1024;

    public static async Task RunAsync(WebSocket socket, Func<HostSession?> findSession, CancellationToken cancellationToken)
    {
        using var closed = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var reading = ReadInputAsync(socket, findSession, closed.Token);
        var writing = WriteOutputAsync(socket, findSession, closed.Token);
        if (await Task.WhenAny(reading, writing).ConfigureAwait(false) == writing && writing.IsCompletedSuccessfully)
        {
            // The last message said why. Let the page answer the close: cancelling the read would cut the socket off
            // before that message arrives.
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, cancellationToken).ConfigureAwait(false);
            await Task.WhenAny(reading, Task.Delay(CloseLimit, cancellationToken)).ConfigureAwait(false);
        }

        await closed.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(reading, writing).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private static async Task ReadInputAsync(WebSocket socket, Func<HostSession?> findSession, CancellationToken cancellationToken)
    {
        while (await DevUiServer.ReadTextAsync(socket, cancellationToken).ConfigureAwait(false) is { } input)
        {
            if (input.Length == 0 || findSession() is not { } session)
            {
                continue;
            }

            try
            {
                await session.RawAsync(input, cancellationToken, BrowserSource).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is DiagnosticsProtocolException or IOException or ObjectDisposedException or InvalidOperationException)
            {
                // The app has exited or is being restarted: like keys pressed at a dead terminal, this input is lost.
            }
        }
    }

    private static async Task WriteOutputAsync(WebSocket socket, Func<HostSession?> findSession, CancellationToken cancellationToken)
    {
        MirrorState? state = null;
        while (true)
        {
            (state, var message) = await NextAsync(findSession(), state, cancellationToken).ConfigureAwait(false);
            if (message is not null)
            {
                await SendAsync(socket, message, cancellationToken).ConfigureAwait(false);
                if (message.Type is "ended" or "unavailable")
                {
                    return;
                }
            }
        }
    }

    /// <summary>
    /// Waits a moment for what comes after <paramref name="after"/>.
    /// </summary>
    /// <param name="session">The session, or <see langword="null"/> when it is gone.</param>
    /// <param name="after">The state the last call returned, or <see langword="null"/> to start with the screen.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>The new state, and what to show, if anything.</returns>
    public static async Task<MirrorResult> NextAsync(HostSession? session, MirrorState? after, CancellationToken cancellationToken)
    {
        if (session?.OpenMirror() is not { } source)
        {
            return new MirrorResult(null, new MirrorMessage(session is null ? "ended" : "unavailable"));
        }

        if (source.Output is not { } output)
        {
            await Task.Delay(CheckInterval, cancellationToken).ConfigureAwait(false);
            return new MirrorResult(after, null);
        }

        // The size is read after the output: output that belongs to a new size is dropped for a new screen.
        var position = after?.Position ?? 0;
        var (offset, next, data) = output.Read(position, MaxOutputBytes);
        if (after is null || after != new MirrorState(output.Id, source.Size.Width, source.Size.Height, offset))
        {
            var snapshot = await ReadSnapshotAsync(source, output, cancellationToken).ConfigureAwait(false);
            var (width, height) = (snapshot.Frame.Width, snapshot.Frame.Height);
            return new MirrorResult(new MirrorState(output.Id, width, height, snapshot.Position), new MirrorMessage("screen", width, height, Draw(snapshot)));
        }

        if (data.Length > 0)
        {
            return new MirrorResult(after with { Position = next }, new MirrorMessage("output", Data: data));
        }

        await output.WaitAsync(position, CheckInterval, cancellationToken).ConfigureAwait(false);
        return new MirrorResult(after, null);
    }

    // A read of the terminal's output can end inside an escape sequence; the rest follows at once.
    private static async Task<PtyTerminalSnapshot> ReadSnapshotAsync(IMirrorSource source, OutputRing output, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            if (source.ReadSnapshot(output, out var snapshot) || attempt == BoundaryAttempts)
            {
                return snapshot;
            }

            await Task.Delay(BoundaryInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Writes the terminal output that puts a new terminal of the same size into the state of <paramref name="snapshot"/>.
    /// </summary>
    internal static string Draw(PtyTerminalSnapshot snapshot)
    {
        var frame = snapshot.Frame;
        var text = new StringBuilder("\u001bc");
        SetMode(text, 1049, frame.ActiveBuffer == TerminalScreenBuffer.Alternate);
        for (var row = 0; row < frame.Height; row++)
        {
            text.Append(CultureInfo.InvariantCulture, $"\u001b[{row + 1};1H").Append(AnsiScreenWriter.Write(frame, 0, row, frame.Width, 1));
        }

        SetMode(text, 1, snapshot.ApplicationCursorKeys);
        SetMode(text, 1000, frame.MouseTracking.HasFlag(TerminalMouseTracking.Normal));
        SetMode(text, 1002, frame.MouseTracking.HasFlag(TerminalMouseTracking.ButtonEvent));
        SetMode(text, 1003, frame.MouseTracking.HasFlag(TerminalMouseTracking.AnyEvent));
        SetMode(text, 1006, frame.MouseTracking.HasFlag(TerminalMouseTracking.SgrEncoding));
        SetMode(text, 1004, snapshot.FocusReporting);
        SetMode(text, 2004, frame.BracketedPaste);
        text.Append(CultureInfo.InvariantCulture, $"\u001b[{frame.CursorY + 1};{frame.CursorX + 1}H");
        if (!frame.CursorVisible)
        {
            text.Append("\u001b[?25l");
        }

        return text.ToString();
    }

    // After the reset every mode is off.
    private static void SetMode(StringBuilder text, int mode, bool on)
    {
        if (on)
        {
            text.Append(CultureInfo.InvariantCulture, $"\u001b[?{mode}h");
        }
    }

    private static Task SendAsync(WebSocket socket, MirrorMessage message, CancellationToken cancellationToken)
        => socket.SendAsync(
            JsonSerializer.SerializeToUtf8Bytes(message, HostJsonContext.Default.MirrorMessage),
            WebSocketMessageType.Text,
            endOfMessage: true,
            cancellationToken);
}
