// Copyright (c) RazorConsole. All rights reserved.

using System.Globalization;
using System.Text.Json;
using RazorConsole.Core.Diagnostics;
using RazorConsole.Core.Diagnostics.Protocol;
using RazorConsole.Testing.Vt;

namespace RazorConsole.Cli.Imaging;

/// <summary>
/// One change of the terminal in a recording.
/// </summary>
/// <param name="At">When it happens, from the start of the recording.</param>
/// <param name="Output">The output, or <see langword="null"/> for a resize.</param>
/// <param name="Width">For a resize, the new width.</param>
/// <param name="Height">For a resize, the new height.</param>
internal sealed record CastEvent(TimeSpan At, string? Output, int Width = 0, int Height = 0);

/// <summary>
/// How a recording is played back.
/// </summary>
/// <param name="Speed">How much faster than it was recorded.</param>
/// <param name="IdleLimit">Pauses longer than this are cut to it; <see langword="null"/> uses the file's own limit, or 5 s.</param>
/// <param name="Fps">How many pictures a second at most.</param>
/// <param name="LastFrame">How long the last picture stays.</param>
internal sealed record CastPlayback(double Speed, TimeSpan? IdleLimit, int Fps, TimeSpan LastFrame);

/// <summary>
/// The screen during one stretch of a recording.
/// </summary>
/// <param name="Cells">The cells, row by row, on a canvas of the largest size the recording reaches.</param>
/// <param name="Cursor">The cell of a visible cursor.</param>
/// <param name="Duration">How long the screen stays like this.</param>
internal sealed record CastPicture(ScreenCell[][] Cells, (int X, int Y)? Cursor, TimeSpan Duration);

/// <summary>
/// An asciicast file (version 2 or 3): read it, and play it into pictures of the screen.
/// </summary>
internal sealed class CastRecording
{
    private const int MaximumSize = 1000;
    private const int MaximumCells = 100_000;

    private static readonly TimeSpan DefaultIdleLimit = TimeSpan.FromSeconds(5);

    private CastRecording(int width, int height, TimeSpan? idleLimit, IReadOnlyList<CastEvent> events)
    {
        Width = width;
        Height = height;
        IdleLimit = idleLimit;
        Events = events;
    }

    /// <summary>Gets the width the terminal starts with.</summary>
    public int Width { get; }

    /// <summary>Gets the height the terminal starts with.</summary>
    public int Height { get; }

    /// <summary>Gets the pause limit the file asks for.</summary>
    public TimeSpan? IdleLimit { get; }

    /// <summary>Gets the output and resize events, in order.</summary>
    public IReadOnlyList<CastEvent> Events { get; }

    /// <summary>Gets the widest the terminal gets.</summary>
    public int CanvasWidth => Events.Aggregate(Width, static (width, item) => Math.Max(width, item.Width));

    /// <summary>Gets the highest the terminal gets.</summary>
    public int CanvasHeight => Events.Aggregate(Height, static (height, item) => Math.Max(height, item.Height));

    /// <summary>
    /// Reads an asciicast file.
    /// </summary>
    /// <param name="text">The file.</param>
    /// <returns>The recording.</returns>
    /// <exception cref="FormatException">The text is not an asciicast of version 2 or 3.</exception>
    public static CastRecording Parse(string text)
    {
        using var reader = new StringReader(text);
        var header = reader.ReadLine() ?? throw new FormatException("The file is empty.");
        int version;
        int width;
        int height;
        TimeSpan? idleLimit = null;
        try
        {
            using var document = JsonDocument.Parse(header);
            var root = document.RootElement;
            version = root.GetProperty("version").GetInt32();
            if (version is not (2 or 3))
            {
                throw new FormatException($"asciicast version {version} is not supported; only 2 and 3.");
            }

            var term = version == 3 ? root.GetProperty("term") : root;
            width = term.GetProperty(version == 3 ? "cols" : "width").GetInt32();
            height = term.GetProperty(version == 3 ? "rows" : "height").GetInt32();
            if (root.TryGetProperty("idle_time_limit", out var limit) && limit.ValueKind == JsonValueKind.Number && limit.GetDouble() > 0)
            {
                idleLimit = TimeSpan.FromSeconds(Math.Min(limit.GetDouble(), 3600));
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new FormatException("The first line is not an asciicast header.", ex);
        }

        CheckSize(width, height, line: 1);

        var events = new List<CastEvent>();
        var at = 0d;
        var number = 1;
        while (reader.ReadLine() is { } line)
        {
            number++;
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            try
            {
                using var document = JsonDocument.Parse(line);
                var item = document.RootElement;
                var time = item[0].GetDouble();

                // Version 3 counts from the previous event, version 2 from the start.
                at = version == 3 ? at + Math.Max(0, time) : Math.Max(at, time);
                var kind = item[1].GetString();
                var data = item[2].GetString() ?? string.Empty;
                var when = TimeSpan.FromSeconds(at);
                if (kind == "o")
                {
                    events.Add(new CastEvent(when, data));
                }
                else if (kind == "r")
                {
                    var parts = data.Split('x');
                    var columns = int.Parse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture);
                    var rows = int.Parse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture);
                    CheckSize(columns, rows, number);
                    events.Add(new CastEvent(when, null, columns, rows));
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or IndexOutOfRangeException or OverflowException or ArgumentException)
            {
                throw new FormatException($"Line {number} is not an asciicast event.", ex);
            }
        }

        return new CastRecording(width, height, idleLimit, events);
    }

    /// <summary>
    /// Plays the recording and yields the screen each time it changes, at most <see cref="CastPlayback.Fps"/> times a
    /// second.
    /// </summary>
    /// <param name="playback">The speed and timing.</param>
    /// <returns>The pictures, at least one.</returns>
    public IEnumerable<CastPicture> Play(CastPlayback playback)
    {
        var emulator = new VtEmulator(Width, Height);
        var canvasWidth = CanvasWidth;
        var canvasHeight = CanvasHeight;
        var idleLimit = playback.IdleLimit ?? IdleLimit ?? DefaultIdleLimit;
        var step = TimeSpan.FromSeconds(1d / playback.Fps);

        // The times as played: long pauses cut, then everything sped up.
        var times = new TimeSpan[Events.Count];
        var played = TimeSpan.Zero;
        var recorded = TimeSpan.Zero;
        for (var i = 0; i < Events.Count; i++)
        {
            var pause = Events[i].At - recorded;
            recorded = Events[i].At;
            played += (pause > idleLimit ? idleLimit : pause) / playback.Speed;
            times[i] = played;
        }

        CastPicture? shown = null;
        var shownAt = TimeSpan.Zero;
        var index = 0;
        while (index < Events.Count)
        {
            var start = times[index];

            // Everything within one step makes one picture, and so does an update the app asked to show at once.
            while (index < Events.Count && (times[index] < start + step || emulator.SynchronizedOutput))
            {
                var item = Events[index++];
                if (item.Output is { } output)
                {
                    emulator.Feed(output);
                }
                else
                {
                    emulator.Resize(item.Width, item.Height);
                }
            }

            var picture = Capture(emulator, canvasWidth, canvasHeight);
            if (shown is null)
            {
                (shown, shownAt) = (picture, start);
            }
            else if (!Same(shown, picture))
            {
                yield return shown with { Duration = start - shownAt };
                (shown, shownAt) = (picture, start);
            }
        }

        shown ??= Capture(emulator, canvasWidth, canvasHeight);
        yield return shown with { Duration = played - shownAt + playback.LastFrame };
    }

    private static void CheckSize(int width, int height, int line)
    {
        if (width is < 1 or > MaximumSize || height is < 1 or > MaximumSize || width * height > MaximumCells)
        {
            throw new FormatException($"Line {line}: a terminal of {width}x{height} cells is too large to draw.");
        }
    }

    private static CastPicture Capture(VtEmulator emulator, int width, int height)
    {
        var frame = emulator.CreateFrame(0, DateTimeOffset.UnixEpoch);
        var cells = new ScreenCell[height][];
        var blank = new ScreenCell(" ");
        for (var y = 0; y < height; y++)
        {
            var row = cells[y] = new ScreenCell[width];
            for (var x = 0; x < width; x++)
            {
                row[x] = x < frame.Width && y < frame.Height ? DiagnosticsScreenReader.ToScreenCell(frame[x, y]) : blank;
            }
        }

        (int X, int Y)? cursor = frame.CursorVisible ? (frame.CursorX, frame.CursorY) : null;
        return new CastPicture(cells, cursor, TimeSpan.Zero);
    }

    private static bool Same(CastPicture left, CastPicture right)
    {
        if (left.Cursor != right.Cursor)
        {
            return false;
        }

        for (var y = 0; y < left.Cells.Length; y++)
        {
            for (var x = 0; x < left.Cells[y].Length; x++)
            {
                var a = left.Cells[y][x];
                var b = right.Cells[y][x];
                if (a.Text != b.Text || a.Fg != b.Fg || a.Bg != b.Bg
                    || !(a.Decoration ?? []).SequenceEqual(b.Decoration ?? []))
                {
                    return false;
                }
            }
        }

        return true;
    }
}
