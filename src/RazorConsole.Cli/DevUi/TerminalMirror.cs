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
/// <c>unavailable</c>: the session has no terminal. <c>ended</c>: the session is gone.</param>
/// <param name="Cols">For <c>screen</c>: the width in columns.</param>
/// <param name="Rows">For <c>screen</c>: the height in rows.</param>
/// <param name="Data">For <c>screen</c> and <c>output</c>: terminal output.</param>
internal sealed record MirrorMessage(string Type, int? Cols = null, int? Rows = null, string? Data = null);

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
            if (input.Length == 0 || findSession() is not PtySession session)
            {
                continue;
            }

            try
            {
                await session.RawAsync(input, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is DiagnosticsProtocolException or IOException or ObjectDisposedException or InvalidOperationException)
            {
                // The app has exited or is being restarted: like keys pressed at a dead terminal, this input is lost.
            }
        }
    }

    private static async Task WriteOutputAsync(WebSocket socket, Func<HostSession?> findSession, CancellationToken cancellationToken)
    {
        OutputRing? output = null;
        (int Width, int Height) size = default;
        long position = 0;
        while (true)
        {
            switch (findSession())
            {
                case null:
                    await SendAsync(socket, new MirrorMessage("ended"), cancellationToken).ConfigureAwait(false);
                    return;

                case not PtySession:
                    await SendAsync(socket, new MirrorMessage("unavailable"), cancellationToken).ConfigureAwait(false);
                    return;

                case PtySession session:
                    // The size is read after the output: output that belongs to a new size is dropped for a new screen.
                    var current = session.RawOutput;
                    var (offset, next, data) = current.Read(position, MaxOutputBytes);
                    var currentSize = (session.Terminal.Width, session.Terminal.Height);
                    if (current != output || currentSize != size || offset != position)
                    {
                        var snapshot = await ReadSnapshotAsync(session, current, cancellationToken).ConfigureAwait(false);
                        output = current;
                        position = snapshot.Position;
                        size = (snapshot.Frame.Width, snapshot.Frame.Height);
                        await SendAsync(socket, new MirrorMessage("screen", size.Width, size.Height, Draw(snapshot)), cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    if (data.Length > 0)
                    {
                        position = next;
                        await SendAsync(socket, new MirrorMessage("output", Data: data), cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    await current.WaitAsync(position, CheckInterval, cancellationToken).ConfigureAwait(false);
                    break;
            }
        }
    }

    // A read of the terminal's output can end inside an escape sequence; the rest follows at once.
    private static async Task<PtyTerminalSnapshot> ReadSnapshotAsync(PtySession session, OutputRing output, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            if (session.ReadSnapshot(output, out var snapshot) || attempt == BoundaryAttempts)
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
