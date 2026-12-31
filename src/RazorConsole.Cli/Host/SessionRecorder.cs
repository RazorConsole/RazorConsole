// Copyright (c) RazorConsole. All rights reserved.

using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Channels;
using RazorConsole.Core.Diagnostics.Protocol;
using RazorConsole.Testing;
using RazorConsole.Testing.Vt;

namespace RazorConsole.Cli.Host;

/// <summary>
/// What a recording holds: the asciicast file and what is in it.
/// </summary>
/// <param name="Text">The asciicast v3 file.</param>
/// <param name="Duration">How long the recording plays.</param>
/// <param name="Events">How many output and resize events it has.</param>
/// <param name="Truncated">Whether it stopped growing at <see cref="SessionRecorder.MaxRecordingBytes"/>, so it ends before the session did.</param>
internal sealed record CastDocument(string Text, TimeSpan Duration, int Events, bool Truncated);

/// <summary>
/// Records a session's terminal output with timestamps, so a stretch of it can be saved as an asciinema recording.
/// </summary>
/// <remarks>
/// <para>
/// The terminal's raw output observer runs under the terminal's lock, so <see cref="Output"/> only timestamps the
/// chunk and queues it. One consumer task applies the queue in order to a private emulator and to the event ring, and
/// runs every command (start, stop, save), so none of the state needs a lock and a command sees every earlier chunk.
/// </para>
/// <para>
/// A recording can start in the middle of a session, so it begins with the screen as it was: the emulator is read
/// into a checkpoint every <see cref="CheckpointInterval"/> of output, and a recording starts from a checkpoint and
/// replays only the events after it. The ring keeps the last <see cref="RingAge"/> and <see cref="RingBytes"/>; it
/// drops events only up to a checkpoint it keeps, so every kept event has one before it.
/// </para>
/// </remarks>
internal sealed class SessionRecorder : IDisposable
{
    public static readonly TimeSpan RingAge = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan CheckpointInterval = TimeSpan.FromSeconds(2);
    public const int RingBytes = 16 * 1024 * 1024;
    public const int MaxRecordingBytes = 64 * 1024 * 1024;
    private const long DefaultRecordingMilliseconds = 30_000;

    private readonly TimeProvider _time;
    private readonly long _start;
    private readonly Channel<Item> _queue = Channel.CreateUnbounded<Item>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Task _consumer;

    // Consumer-only state.
    private VtEmulator _emulator;
    private readonly List<Event> _ring = [];
    private readonly List<Checkpoint> _checkpoints = [];
    private long _ringBytes;
    private long _sequence;
    private Recording? _recording;
    private int _recordingFlag;

    public SessionRecorder(int width, int height, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _start = _time.GetTimestamp();
        _emulator = new VtEmulator(width, height);
        _checkpoints.Add(Capture(TimeSpan.Zero));
        _consumer = Task.Run(ConsumeAsync);
    }

    /// <summary>
    /// Gets whether a recording started with <see cref="StartAsync"/> has not stopped.
    /// </summary>
    public bool IsRecording => Volatile.Read(ref _recordingFlag) != 0;

    /// <summary>
    /// The raw output observer: queues a chunk of the session's output.
    /// </summary>
    /// <param name="output">The chunk.</param>
    public void Output(ReadOnlySpan<char> output)
    {
        if (!output.IsEmpty)
        {
            _queue.Writer.TryWrite(new OutputItem(Elapsed(), output.ToString()));
        }
    }

    /// <summary>
    /// Queues a terminal resize.
    /// </summary>
    /// <param name="width">The new width.</param>
    /// <param name="height">The new height.</param>
    public void Resize(int width, int height) => _queue.Writer.TryWrite(new ResizeItem(Elapsed(), width, height, Reset: false));

    /// <summary>
    /// Queues a restart of the application: the screen starts again at <paramref name="width"/> by <paramref name="height"/>.
    /// </summary>
    /// <param name="width">The width of the new terminal.</param>
    /// <param name="height">The height of the new terminal.</param>
    public void Restart(int width, int height) => _queue.Writer.TryWrite(new ResizeItem(Elapsed(), width, height, Reset: true));

    /// <summary>
    /// Builds a recording of the last <paramref name="last"/> of output, or a little more: it starts at the checkpoint
    /// at or before that time. The recording ends at the screen as it is now.
    /// </summary>
    /// <param name="last">How far back to start.</param>
    /// <returns>The recording.</returns>
    public Task<CastDocument> SaveLastAsync(TimeSpan last)
        => RunAsync(() =>
        {
            var from = Elapsed() - last;
            var checkpoint = _checkpoints.LastOrDefault(point => point.At <= from) ?? _checkpoints[0];
            return BuildCast(checkpoint, _ring.Where(item => item.Sequence > checkpoint.Sequence).ToList(), truncated: false);
        });

    /// <summary>
    /// Starts recording from the screen as it is now.
    /// </summary>
    /// <returns><see langword="true"/> when it started, <see langword="false"/> when a recording was already running.</returns>
    public Task<bool> StartAsync()
        => RunAsync(() =>
        {
            if (_recording is not null)
            {
                return false;
            }

            _recording = new Recording(Capture(Elapsed()));
            Volatile.Write(ref _recordingFlag, 1);
            return true;
        });

    /// <summary>
    /// Stops the recording that <see cref="StartAsync"/> started.
    /// </summary>
    /// <returns>The recording, or <see langword="null"/> when none was running.</returns>
    public Task<CastDocument?> StopAsync()
        => RunAsync(() =>
        {
            if (_recording is not { } recording)
            {
                return null;
            }

            _recording = null;
            Volatile.Write(ref _recordingFlag, 0);
            return BuildCast(recording.Start, recording.Events, recording.Truncated);
        });

    /// <summary>
    /// Starts or stops a recording of the terminal, or saves its last stretch, as an asciinema file.
    /// </summary>
    /// <param name="session">The session's name, for a file without a path.</param>
    /// <param name="stateDirectory">Where files without a path go.</param>
    /// <param name="parameters">What to do and where to write.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>What was done and, for a file, where it is.</returns>
    public async Task<RecordResult> RecordAsync(string session, string stateDirectory, RecordParams parameters, CancellationToken cancellationToken)
    {
        switch (parameters.Action)
        {
            case "start":
                return await StartAsync().ConfigureAwait(false)
                    ? new RecordResult("start", null, 0, 0, 0, Recording: true, Truncated: false)
                    : throw InvalidParams("A recording is already running; stop it first.");

            case "stop":
            {
                var document = await StopAsync().ConfigureAwait(false) ?? throw InvalidParams("No recording is running; start one first.");
                return await WriteRecordingAsync("stop", document, parameters.Path ?? DefaultPath(), cancellationToken).ConfigureAwait(false);
            }

            case "save":
            {
                var last = TimeSpan.FromMilliseconds(parameters.LastMs ?? DefaultRecordingMilliseconds);
                if (last <= TimeSpan.Zero || last > SessionRecorder.RingAge)
                {
                    throw InvalidParams("last must be greater than 0 and at most 10 minutes.");
                }

                var document = await SaveLastAsync(last).ConfigureAwait(false);
                return await WriteRecordingAsync("save", document, parameters.Path ?? DefaultPath(), cancellationToken).ConfigureAwait(false);
            }

            default:
                throw InvalidParams("action must be start, stop or save.");
        }

        string DefaultPath() => Path.Combine(stateDirectory, "recordings", $"{session}-{_time.GetUtcNow():yyyyMMdd'T'HHmmss'Z'}.cast");
    }

    private async Task<RecordResult> WriteRecordingAsync(string action, CastDocument document, string file, CancellationToken cancellationToken)
    {
        if (!Path.IsPathRooted(file))
        {
            throw InvalidParams("The recording path must be absolute.");
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, document.Text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw InvalidParams($"Cannot write the recording to '{file}': {ex.Message}");
        }

        return new RecordResult(action, file, document.Duration.TotalSeconds, document.Events, new FileInfo(file).Length, IsRecording, document.Truncated);
    }

    public void Dispose()
    {
        _queue.Writer.TryComplete();
        _consumer.Wait(TimeSpan.FromSeconds(2));
    }

    private TimeSpan Elapsed() => _time.GetElapsedTime(_start);

    // Runs on the consumer task, after everything queued before it.
    private async Task<T> RunAsync<T>(Func<T> command)
    {
        var item = new CommandItem(() => command()!);
        if (!_queue.Writer.TryWrite(item))
        {
            throw new ObjectDisposedException(nameof(SessionRecorder));
        }

        return (T)await item.Completion.Task.ConfigureAwait(false);
    }

    private async Task ConsumeAsync()
    {
        await foreach (var item in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            switch (item)
            {
                case OutputItem output:
                    _emulator.Feed(output.Data);
                    Add(new Event(++_sequence, output.At, output.Data, 0, 0));
                    break;

                case ResizeItem resize:
                    if (resize.Reset)
                    {
                        // A new process on a new terminal: reset everything the old one left on screen.
                        _emulator = new VtEmulator(resize.Width, resize.Height);
                        Add(new Event(++_sequence, resize.At, "\u001bc", resize.Width, resize.Height));
                    }
                    else
                    {
                        _emulator.Resize(resize.Width, resize.Height);
                        Add(new Event(++_sequence, resize.At, null, resize.Width, resize.Height));
                    }

                    break;

                case CommandItem command:
                    try
                    {
                        command.Completion.SetResult(command.Run());
                    }
                    catch (Exception ex)
                    {
                        command.Completion.SetException(ex);
                    }

                    break;
            }
        }
    }

    private void Add(Event item)
    {
        _ring.Add(item);
        _ringBytes += item.Size;
        if (_recording is { } recording)
        {
            recording.Add(item);
        }

        if (item.At - _checkpoints[^1].At >= CheckpointInterval)
        {
            _checkpoints.Add(Capture(item.At, item.Sequence));
        }

        TrimRing(item.At);
    }

    // Drops the oldest events while the ring is too old or too big, but only up to a checkpoint that stays.
    private void TrimRing(TimeSpan now)
    {
        while (_checkpoints.Count > 1 && (_ringBytes > RingBytes || now - _checkpoints[0].At > RingAge))
        {
            var keep = _checkpoints[1];
            var drop = 0;
            while (drop < _ring.Count && _ring[drop].Sequence <= keep.Sequence)
            {
                _ringBytes -= _ring[drop].Size;
                drop++;
            }

            _ring.RemoveRange(0, drop);
            _checkpoints.RemoveAt(0);
        }
    }

    private Checkpoint Capture(TimeSpan at, long? sequence = null)
    {
        var frame = _emulator.CreateFrame(0, DateTimeOffset.UnixEpoch);
        return new Checkpoint(sequence ?? _sequence, at, ScreenSequence(frame), frame.Width, frame.Height);
    }

    /// <summary>
    /// Writes the escape sequences that draw <paramref name="frame"/> on a cleared terminal: the buffer it was in, its
    /// cells and the cursor.
    /// </summary>
    /// <param name="frame">The frame.</param>
    /// <returns>The sequences.</returns>
    internal static string ScreenSequence(PtyTerminalFrame frame)
    {
        var screen = new StringBuilder();
        if (frame.ActiveBuffer == TerminalScreenBuffer.Alternate)
        {
            screen.Append("\u001b[?1049h");
        }

        screen.Append("\u001b[0m\u001b[2J");
        for (var row = 0; row < frame.Height; row++)
        {
            screen.Append(CultureInfo.InvariantCulture, $"\u001b[{row + 1};1H");
            screen.Append(AnsiScreenWriter.Write(frame, 0, row, frame.Width, 1));
        }

        screen.Append(CultureInfo.InvariantCulture, $"\u001b[{frame.CursorY + 1};{frame.CursorX + 1}H");
        screen.Append(frame.CursorVisible ? "\u001b[?25h" : "\u001b[?25l");
        return screen.ToString();
    }

    private CastDocument BuildCast(Checkpoint start, IReadOnlyList<Event> events, bool truncated)
    {
        var text = new StringBuilder();
        using var buffer = new MemoryStream();

        var timestamp = _time.GetUtcNow() - (Elapsed() - start.At);
        text.Append(CultureInfo.InvariantCulture, $"{{\"version\":3,\"term\":{{\"cols\":{start.Width},\"rows\":{start.Height},\"type\":\"xterm-256color\"}},\"timestamp\":{timestamp.ToUnixTimeSeconds()}}}\n");
        AppendEvent(text, buffer, TimeSpan.Zero, "o", start.Screen);

        var previous = start.At;
        var last = start.At;
        foreach (var item in events)
        {
            var interval = item.At - previous;
            if (item.Data is { } data)
            {
                AppendEvent(text, buffer, interval, "o", data);
            }
            else
            {
                AppendEvent(text, buffer, interval, "r", string.Create(CultureInfo.InvariantCulture, $"{item.Width}x{item.Height}"));
            }

            previous = item.At;
            last = item.At;
        }

        return new CastDocument(text.ToString(), last - start.At, events.Count, truncated);
    }

    private static void AppendEvent(StringBuilder text, MemoryStream buffer, TimeSpan interval, string kind, string data)
    {
        buffer.SetLength(0);
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartArray();
            writer.WriteNumberValue(Math.Round(Math.Max(0, interval.TotalSeconds), 6));
            writer.WriteStringValue(kind);
            writer.WriteStringValue(data);
            writer.WriteEndArray();
        }

        text.Append(Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length)).Append('\n');
    }

    private static DiagnosticsProtocolException InvalidParams(string message)
        => new(DiagnosticsErrorCodes.InvalidParams, message);

    private abstract record Item;

    private sealed record OutputItem(TimeSpan At, string Data) : Item;

    private sealed record ResizeItem(TimeSpan At, int Width, int Height, bool Reset) : Item;

    private sealed record CommandItem(Func<object> Run) : Item
    {
        public TaskCompletionSource<object> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>
    /// One output chunk (<c>Data</c>), or a resize (<c>Data</c> is <see langword="null"/>), in the order it arrived.
    /// </summary>
    private sealed record Event(long Sequence, TimeSpan At, string? Data, int Width, int Height)
    {
        public long Size => (Data?.Length ?? 0) * 2L + 32;
    }

    /// <summary>
    /// The screen after the event <see cref="Sequence"/>, as the sequences that draw it.
    /// </summary>
    private sealed record Checkpoint(long Sequence, TimeSpan At, string Screen, int Width, int Height);

    private sealed class Recording(Checkpoint start)
    {
        public Checkpoint Start { get; } = start;

        public List<Event> Events { get; } = [];

        public bool Truncated { get; private set; }

        private long _bytes;

        public void Add(Event item)
        {
            if (Truncated)
            {
                return;
            }

            _bytes += item.Size;
            if (_bytes > MaxRecordingBytes)
            {
                Truncated = true;
                return;
            }

            Events.Add(item);
        }
    }
}
