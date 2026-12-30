// Copyright (c) RazorConsole. All rights reserved.

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using RazorConsole.Cli.Operations;
using RazorConsole.Core.Diagnostics;
using RazorConsole.Core.Diagnostics.Protocol;
using RazorConsole.Core.Input;
using RazorConsole.Core.Rendering;
using RazorConsole.Testing;
using RazorConsole.Testing.Vt;

namespace RazorConsole.Cli.Host;

/// <summary>
/// One application running in a pseudoterminal inside the session host.
/// </summary>
/// <remarks>
/// Input and screen reads hold the session's operation lock, so they are serialized and a screen read sees the
/// effect of earlier input as far as the app has drawn it. Nothing else takes the lock; later waits run concurrently.
/// The raw output is kept in an <see cref="OutputRing"/> fed by the terminal's raw output observer.
/// </remarks>
internal sealed class PtySession : HostSession
{
    public const string SessionKind = "pty";

    private const int TerminalRawOutputCapacity = 64 * 1024;
    private const long DefaultRecordingMilliseconds = 30_000;
    private const int OutputTailLines = 40;
    private const string DefaultConfiguration = "Debug";
    private static readonly TimeSpan OutputGracePeriod = TimeSpan.FromSeconds(2);
    private const string CliHomeVariable = "RAZORCONSOLE_CLI_HOME";
    private static readonly TimeSpan BuildTimeout = TimeSpan.FromMinutes(10);

    private readonly SemaphoreSlim _operations = new(1, 1);
    private readonly string _ledgerFile;
    private readonly string _stateDirectory;
    private readonly AppLayer _app;
    private PtyTerminal _terminal;
    private OutputRing _output;
    private readonly SessionRecorder _recorder;
    private DateTimeOffset _startedAt;
    private string _token;
    private readonly TimeProvider _time;
    private long _firstFrameAt;
    private int _disposed;

    private PtySession(string name, StartParams spec, string ledgerFile, string stateDirectory, string token, PtyTerminal terminal, OutputRing output, SessionRecorder recorder, string command, TimeProvider time)
        : base(name)
    {
        _time = time;
        _recorder = recorder;
        Spec = spec;
        Command = command;
        _ledgerFile = ledgerFile;
        _stateDirectory = stateDirectory;
        _token = token;
        _terminal = terminal;
        _output = output;
        _startedAt = DateTimeOffset.UtcNow;
        _app = new AppLayer(
            () => AppPairing.Locate(_stateDirectory, _token, _terminal.ProcessId),
            GraceElapsed,
            () => _terminal.HasExited ? ProcessExited() : null);
    }

    public override string Kind => SessionKind;

    public override AppLayer App => _app;

    public override bool HasExited => _terminal.HasExited;

    public override int? ExitCode => _terminal.ExitCode;

    public override long Activity => _output.End;

    /// <summary>
    /// What was started, kept for <c>restart</c>.
    /// </summary>
    public StartParams Spec { get; }

    public string Command { get; }

    public PtyTerminal Terminal => _terminal;

    /// <summary>
    /// The raw output of the running process; a restart starts a new one.
    /// </summary>
    public OutputRing RawOutput => _output;

    /// <summary>
    /// The screen now, with the position in <paramref name="output"/> that it shows.
    /// </summary>
    /// <param name="output">The output the position refers to.</param>
    /// <param name="snapshot">The screen, its modes and the position.</param>
    /// <returns>Whether the output after the position starts with a whole escape sequence.</returns>
    public bool ReadSnapshot(OutputRing output, out PtyTerminalSnapshot snapshot) => _terminal.ReadSnapshot(() => output.End, out snapshot);

    public override SessionInfo Info => new(
        Name,
        SessionKind,
        _terminal.ProcessId,
        _terminal.Width,
        _terminal.Height,
        Command,
        _startedAt,
        _terminal.HasExited,
        _terminal.ExitCode,
        _app.Describe(),
        Spec.Framework,
        Spec.Configuration);

    public override PtySession RequirePty(string verb) => this;

    public override JsonElement AdjustAppResult(string method, JsonElement result)
    {
        if (method != DiagnosticsAppMethods.InspectAt
            || JsonSerializer.Deserialize(result, DiagnosticsJsonContext.Default.InspectAtResult) is not { } at)
        {
            return result;
        }

        var frame = _terminal.CurrentFrame;
        var cell = at.X >= 0 && at.Y >= 0 && at.X < frame.Width && at.Y < frame.Height
            ? DiagnosticsScreenReader.ToScreenCell(frame[at.X, at.Y])
            : null;
        return JsonSerializer.SerializeToElement(at with { Cell = cell }, DiagnosticsJsonContext.Default.InspectAtResult);
    }

    /// <summary>
    /// Starts the target of <paramref name="spec"/>, records it in the ledger and, unless
    /// <see cref="StartParams.NoWait"/>, waits for its first frame. The app is told the session's token and the
    /// host's state directory, so its diagnostics endpoint can be paired with the session.
    /// </summary>
    public static async Task<PtySession> StartAsync(string name, StartParams spec, string ledgerFile, string stateDirectory, TimeProvider time, CancellationToken cancellationToken)
    {
        // Pinned in the spec, so restart runs the same framework and configuration without evaluating the project again.
        if (spec.TargetKind == StartTargetKind.Project)
        {
            var configuration = string.IsNullOrWhiteSpace(spec.Configuration) ? DefaultConfiguration : spec.Configuration;
            spec = spec with
            {
                Configuration = configuration,
                Framework = await ProjectFramework.ResolveAsync(spec.TargetPath, spec.Framework, configuration, cancellationToken).ConfigureAwait(false),
            };
        }

        // Only for this start: a later restart builds, unless its caller did.
        var build = !spec.NoBuild;
        spec = spec with { NoBuild = false };
        var token = AppPairing.NewToken();
        var (options, command) = await CreateOptionsAsync(spec, build, stateDirectory, token, cancellationToken).ConfigureAwait(false);
        var output = new OutputRing();
        var recorder = new SessionRecorder(options.Width, options.Height, time);
        options.RawOutputObserver = chars =>
        {
            output.Append(chars);
            recorder.Output(chars);
        };
        options.RawOutputCapacity = TerminalRawOutputCapacity;

        PtyTerminal terminal;
        try
        {
            terminal = await StartTerminalAsync(options, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            recorder.Dispose();
            throw;
        }

        var session = new PtySession(name, spec, ledgerFile, stateDirectory, token, terminal, output, recorder, command, time);
        try
        {
            session.WriteLedger();
            await session.WaitForFirstFrameAsync(cancellationToken).ConfigureAwait(false);
            return session;
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public override async Task<StopResult> StopAsync(TimeSpan timeout)
    {
        var killed = false;
        if (!_terminal.HasExited)
        {
            try
            {
                await _terminal.SendTerminalInputAsync("\u0003").ConfigureAwait(false);
                await _terminal.WaitForExitAsync(timeout).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TerminalTimeoutException or IOException or InvalidOperationException or ObjectDisposedException)
            {
                killed = !_terminal.HasExited;
            }
        }

        var exitCode = _terminal.ExitCode;
        await DisposeAsync().ConfigureAwait(false);
        if (killed)
        {
            exitCode = _terminal.ExitCode;
        }

        return new StopResult(exitCode, killed);
    }

    /// <summary>
    /// Kills the process but keeps the session, so that its files can be replaced before a restart.
    /// </summary>
    public Task HaltAsync(CancellationToken cancellationToken)
        => WithLockAsync(
            async () =>
            {
                await _terminal.DisposeAsync().ConfigureAwait(false);
                return true;
            },
            cancellationToken);

    /// <summary>
    /// Kills the process and starts the same target again under the same name.
    /// </summary>
    /// <param name="timeout">How long the first frame may take.</param>
    /// <param name="build">Whether to build a project first.</param>
    /// <param name="cancellationToken">Cancels the restart.</param>
    public async Task RestartAsync(TimeSpan timeout, bool build, CancellationToken cancellationToken)
    {
        await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _terminal.DisposeAsync().ConfigureAwait(false);
            await _app.ResetAsync().ConfigureAwait(false);
            var token = AppPairing.NewToken();
            var (options, _) = await CreateOptionsAsync(Spec with { TimeoutMs = (long)timeout.TotalMilliseconds }, build, _stateDirectory, token, cancellationToken).ConfigureAwait(false);
            var output = new OutputRing();
            options.RawOutputObserver = chars =>
            {
                output.Append(chars);
                _recorder.Output(chars);
            };
            options.RawOutputCapacity = TerminalRawOutputCapacity;
            options.Width = _terminal.Width;
            options.Height = _terminal.Height;
            _recorder.Restart(options.Width, options.Height);
            _terminal = await StartTerminalAsync(options, cancellationToken).ConfigureAwait(false);
            _output = output;
            _startedAt = DateTimeOffset.UtcNow;
            _token = token;
            Interlocked.Exchange(ref _firstFrameAt, 0);
            WriteLedger();
        }
        finally
        {
            _operations.Release();
        }

        await WaitForFirstFrameAsync(cancellationToken, timeout).ConfigureAwait(false);
    }

    /// <summary>
    /// Starts or stops a recording of the terminal, or saves its last stretch, as an asciinema file.
    /// </summary>
    /// <param name="parameters">What to do and where to write.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>What was done and, for a file, where it is.</returns>
    public async Task<RecordResult> RecordAsync(RecordParams parameters, CancellationToken cancellationToken)
    {
        switch (parameters.Action)
        {
            case "start":
                return await _recorder.StartAsync().ConfigureAwait(false)
                    ? new RecordResult("start", null, 0, 0, 0, Recording: true, Truncated: false)
                    : throw InvalidParams("A recording is already running; stop it first.");

            case "stop":
            {
                var document = await _recorder.StopAsync().ConfigureAwait(false) ?? throw InvalidParams("No recording is running; start one first.");
                return await WriteRecordingAsync("stop", document, parameters.Path, cancellationToken).ConfigureAwait(false);
            }

            case "save":
            {
                var last = TimeSpan.FromMilliseconds(parameters.LastMs ?? DefaultRecordingMilliseconds);
                if (last <= TimeSpan.Zero || last > SessionRecorder.RingAge)
                {
                    throw InvalidParams("last must be greater than 0 and at most 10 minutes.");
                }

                var document = await _recorder.SaveLastAsync(last).ConfigureAwait(false);
                return await WriteRecordingAsync("save", document, parameters.Path, cancellationToken).ConfigureAwait(false);
            }

            default:
                throw InvalidParams("action must be start, stop or save.");
        }
    }

    private async Task<RecordResult> WriteRecordingAsync(string action, CastDocument document, string? path, CancellationToken cancellationToken)
    {
        if (path is not null && !Path.IsPathRooted(path))
        {
            throw InvalidParams("The recording path must be absolute.");
        }

        var file = path ?? Path.Combine(_stateDirectory, "recordings", $"{Name}-{_time.GetUtcNow():yyyyMMdd'T'HHmmss'Z'}.cast");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, document.Text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw InvalidParams($"Cannot write the recording to '{file}': {ex.Message}");
        }

        return new RecordResult(action, file, document.Duration.TotalSeconds, document.Events, new FileInfo(file).Length, _recorder.IsRecording, document.Truncated);
    }

    public Task<ResizeResult> ResizeAsync(int width, int height, CancellationToken cancellationToken)
        => WithLockAsync(
            () =>
            {
                _terminal.Resize(width, height);
                _recorder.Resize(width, height);
                return Task.FromResult(new ResizeResult(width, height));
            },
            cancellationToken);

    public override Task<SentResult> KeysAsync(IReadOnlyList<KeyPress> keys, CancellationToken cancellationToken)
        => InputAsync(
            async () =>
            {
                foreach (var key in keys)
                {
                    await _terminal.SendKeyAsync(key.ToConsoleKeyInfo(), cancellationToken).ConfigureAwait(false);
                }

                return new SentResult(keys.Count);
            },
            cancellationToken);

    public override Task<SentResult> TypeAsync(string text, CancellationToken cancellationToken)
        => InputAsync(
            async () =>
            {
                if (text.Contains('\u001b', StringComparison.Ordinal))
                {
                    throw InvalidParams("type text must not contain ESC; use raw for escape sequences.");
                }

                await _terminal.TypeAsync(text, cancellationToken).ConfigureAwait(false);
                return new SentResult(text.Length);
            },
            cancellationToken);

    public override Task<PasteResult> PasteAsync(string text, CancellationToken cancellationToken)
        => InputAsync(
            async () =>
            {
                var bracketed = _terminal.CurrentFrame.BracketedPaste;
                await _terminal.PasteAsync(text, cancellationToken).ConfigureAwait(false);
                return new PasteResult(bracketed);
            },
            cancellationToken);

    public override Task<RawResult> RawAsync(string data, CancellationToken cancellationToken)
        => InputAsync(
            async () =>
            {
                await _terminal.SendTerminalInputAsync(data, cancellationToken).ConfigureAwait(false);
                return new RawResult(Encoding.UTF8.GetByteCount(data));
            },
            cancellationToken);

    protected override Task<ClickResult> ClickCoreAsync(ClickParams click, CancellationToken cancellationToken)
        => InputAsync(
            async () =>
            {
                ClickTarget? target = null;
                int x, y;
                if (click.Text is { } text)
                {
                    (x, y, var width) = FindText(_terminal.CurrentFrame, text, click.Nth);
                    target = new ClickTarget(text, click.Nth, width);
                }
                else
                {
                    x = click.X ?? throw InvalidParams("click needs x and y, or text.");
                    y = click.Y ?? throw InvalidParams("click needs x and y, or text.");
                    CheckCell(x, y);
                }

                var once = VtInputEncoder.EncodeMouse(new TerminalMouseEvent(TerminalMouseKind.Down, x, y, click.Button))
                    + VtInputEncoder.EncodeMouse(new TerminalMouseEvent(TerminalMouseKind.Up, x, y, click.Button));
                await _terminal.SendTerminalInputAsync(click.Double ? once + once : once, cancellationToken).ConfigureAwait(false);
                return new ClickResult(x, y, target);
            },
            cancellationToken);

    // A RazorConsole app turns mouse reporting on as it enters the alternate screen with its first frame. Mouse
    // reporting alone is not enough: on Windows, ConPTY reports it on its own as soon as the app sets its console
    // input mode, and still drops mouse input sent before the app's first frame.
    protected override async Task WaitForMouseInputAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (timeout <= TimeSpan.Zero)
        {
            return;
        }

        try
        {
            await _terminal.WaitUntilAsync(
                frame => frame.ActiveBuffer == TerminalScreenBuffer.Alternate && frame.MouseTracking != TerminalMouseTracking.None,
                timeout,
                "mouse reporting on the alternate screen",
                cancellationToken).ConfigureAwait(false);
        }
        catch (TerminalTimeoutException)
        {
        }
        catch (InvalidOperationException) when (!cancellationToken.IsCancellationRequested)
        {
            // The app exited: the click reports that itself.
        }
    }

    public override Task<MouseResult> MouseAsync(MouseParams mouse, CancellationToken cancellationToken)
        => InputAsync(
            async () =>
            {
                CheckCell(mouse.X, mouse.Y);
                var input = new TerminalMouseEvent(mouse.Kind, mouse.X, mouse.Y, mouse.Button, mouse.Delta);
                await _terminal.SendMouseAsync(input, cancellationToken).ConfigureAwait(false);
                return new MouseResult(mouse.X, mouse.Y);
            },
            cancellationToken);

    public override Task<PtyScreenResult> ScreenAsync(PtyScreenParams parameters, CancellationToken cancellationToken)
        => WithLockAsync(() => Task.FromResult(ReadScreen(_terminal.CurrentFrame, parameters)), cancellationToken);

    // Waits read the frame without the operation lock, so they run alongside input.
    public override Task<ScreenSnapshot> SnapshotAsync(CancellationToken cancellationToken)
    {
        var frame = _terminal.CurrentFrame;
        NoteFirstFrame(frame);
        return Task.FromResult(new ScreenSnapshot(Lines(frame), frame.Sequence));
    }

    protected override Task<(int Width, int Height)> ScreenSizeAsync(CancellationToken cancellationToken)
        => Task.FromResult((_terminal.Width, _terminal.Height));

    public FramesResult Frames(int last)
    {
        var frames = _terminal.Frames;
        var count = Math.Min(Math.Max(last, 1), frames.Count);
        var result = new List<FrameInfo>(count);
        for (var i = frames.Count - count; i < frames.Count; i++)
        {
            result.Add(new FrameInfo(frames[i].Sequence, frames[i].ObservedAt, Lines(frames[i])));
        }

        return new FramesResult(result);
    }

    /// <summary>
    /// Compares two kept frames line by line: by default the one before the latest with the latest.
    /// </summary>
    public DiffResult Diff(long? from, long? to)
    {
        var frames = _terminal.Frames;
        if (frames.Count == 0)
        {
            return new DiffResult(0, 0, []);
        }

        var after = to is { } toNumber ? FindFrame(frames, toNumber) : frames[^1];
        var before = from is { } fromNumber
            ? FindFrame(frames, fromNumber)
            : frames.LastOrDefault(frame => frame.Sequence < after.Sequence) ?? after;

        var beforeLines = Lines(before);
        var afterLines = Lines(after);
        var changes = new List<LineChange>();
        for (var line = 0; line < Math.Max(beforeLines.Count, afterLines.Count); line++)
        {
            var old = line < beforeLines.Count ? beforeLines[line] : null;
            var current = line < afterLines.Count ? afterLines[line] : null;
            if (!string.Equals(old, current, StringComparison.Ordinal))
            {
                changes.Add(new LineChange(line, old, current));
            }
        }

        return new DiffResult(before.Sequence, after.Sequence, changes);
    }

    public OutputResult Output(long? since, int? maxBytes)
    {
        var (offset, next, data) = _output.Read(since, maxBytes ?? OutputRing.MaxReadBytes);
        return new OutputResult(offset, next, data);
    }

    public override async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _app.DisposeAsync().ConfigureAwait(false);
        await _terminal.DisposeAsync().ConfigureAwait(false);
        _recorder.Dispose();
        try
        {
            File.Delete(_ledgerFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The next host's sweep finds the process gone and removes the entry.
        }
    }

    internal static PtyScreenResult ReadScreen(PtyTerminalFrame frame, PtyScreenParams parameters)
    {
        var region = Clip(parameters.Region, frame.Width, frame.Height);
        var lines = new List<string>(region.Height);
        List<IReadOnlyList<ScreenCell>>? cells = parameters.IncludeCells ? new(region.Height) : null;
        for (var y = region.Y; y < region.Y + region.Height; y++)
        {
            var line = new StringBuilder();
            List<ScreenCell>? row = cells is null ? null : new(region.Width);
            for (var x = region.X; x < region.X + region.Width; x++)
            {
                var cell = frame[x, y];
                line.Append(cell.Text);
                row?.Add(DiagnosticsScreenReader.ToScreenCell(cell));
            }

            lines.Add(line.ToString());
            if (row is not null)
            {
                cells!.Add(row);
            }
        }

        return new PtyScreenResult(
            SessionKind,
            region.Width,
            region.Height,
            new ScreenCursor(frame.CursorX, frame.CursorY, frame.CursorVisible),
            frame.ActiveBuffer == TerminalScreenBuffer.Alternate ? "alternate" : "normal",
            MouseTrackingNames(frame.MouseTracking),
            frame.BracketedPaste,
            lines,
            frame.Sequence,
            parameters.Region is null ? null : region,
            cells,
            parameters.IncludeAnsi ? AnsiScreenWriter.Write(frame, region.X, region.Y, region.Width, region.Height) : null);
    }

    /// <summary>
    /// Finds the <paramref name="nth"/> occurrence of <paramref name="text"/>, row by row, and returns the middle cell
    /// of it and its width in cells.
    /// </summary>
    internal static (int X, int Y, int Width) FindText(TerminalFrame frame, string text, int nth)
        => FindText(frame.Width, frame.Height, (x, y) => frame[x, y].Text, text, nth);

    private static IReadOnlyList<string> Lines(TerminalFrame frame)
    {
        var lines = new string[frame.Height];
        for (var y = 0; y < frame.Height; y++)
        {
            lines[y] = frame.GetLine(y);
        }

        return lines;
    }

    private static PtyTerminalFrame FindFrame(IReadOnlyList<PtyTerminalFrame> frames, long number)
        => frames.FirstOrDefault(frame => frame.Sequence == number)
            ?? throw InvalidParams(
                $"Frame {number} is not kept; frames {frames[0].Sequence} to {frames[^1].Sequence} are.");

    private static IReadOnlyList<string> MouseTrackingNames(TerminalMouseTracking tracking)
    {
        var names = new List<string>();
        if ((tracking & TerminalMouseTracking.Normal) != 0)
        {
            names.Add("normal");
        }

        if ((tracking & TerminalMouseTracking.ButtonEvent) != 0)
        {
            names.Add("buttonEvent");
        }

        if ((tracking & TerminalMouseTracking.AnyEvent) != 0)
        {
            names.Add("anyEvent");
        }

        if ((tracking & TerminalMouseTracking.SgrEncoding) != 0)
        {
            names.Add("sgr");
        }

        return names;
    }

    private static DiagnosticsRegion Clip(DiagnosticsRegion? region, int width, int height)
    {
        if (region is null)
        {
            return new DiagnosticsRegion(0, 0, width, height);
        }

        if (region.X < 0 || region.Y < 0 || region.Width < 0 || region.Height < 0)
        {
            throw InvalidParams("region must not be negative.");
        }

        var x = Math.Min(region.X, width);
        var y = Math.Min(region.Y, height);
        return new DiagnosticsRegion(
            x,
            y,
            (int)Math.Min((long)region.Width, width - x),
            (int)Math.Min((long)region.Height, height - y));
    }

    private static DiagnosticsProtocolException InvalidParams(string message)
        => new(DiagnosticsErrorCodes.InvalidParams, message);

    private static async Task<(PtyTerminalOptions Options, string Command)> CreateOptionsAsync(
        StartParams spec,
        bool build,
        string stateDirectory,
        string token,
        CancellationToken cancellationToken)
    {
        var options = new PtyTerminalOptions
        {
            Width = spec.Width,
            Height = spec.Height,
            TerminalType = spec.TerminalType,
            WorkingDirectory = spec.WorkingDirectory,
        };
        // The app writes its discovery file where the host looks, tagged with the session's token. The user's own
        // environment overrides win, so an app can be pointed elsewhere on purpose.
        options.Environment[DiagnosticsEndpointService.SessionTokenEnvironmentVariableName] = token;
        options.Environment[CliHomeVariable] = stateDirectory;
        foreach (var (name, value) in spec.Environment)
        {
            options.Environment[name] = value;
        }

        if (spec.WorkingDirectory is { } workingDirectory && !Directory.Exists(workingDirectory))
        {
            throw InvalidParams($"The working directory '{workingDirectory}' does not exist.");
        }

        switch (spec.TargetKind)
        {
            case StartTargetKind.Exe:
                RequireFile(spec.TargetPath);
                options.FileName = spec.TargetPath;
                break;

            case StartTargetKind.Dll:
                RequireFile(spec.TargetPath);
                options.FileName = DotnetLocator.Resolve();
                options.Arguments.Add(spec.TargetPath);
                options.WorkingDirectory ??= Path.GetDirectoryName(spec.TargetPath);
                break;

            default:
                if (!Directory.Exists(spec.TargetPath) && !File.Exists(spec.TargetPath))
                {
                    throw InvalidParams($"The project '{spec.TargetPath}' does not exist.");
                }

                var configuration = string.IsNullOrWhiteSpace(spec.Configuration) ? DefaultConfiguration : spec.Configuration;
                if (build)
                {
                    await BuildProjectAsync(spec.TargetPath, spec.Framework, configuration, cancellationToken).ConfigureAwait(false);
                }

                options.FileName = DotnetLocator.Resolve();

                // The directory picks the SDK (global.json, a version manager's shim), so the run uses the project's
                // like the build did; the host's own directory is the state directory, which would pick another one.
                options.WorkingDirectory ??= ProjectFramework.ProjectDirectory(spec.TargetPath);
                options.Arguments.Add("run");
                options.Arguments.Add("--no-build");
                options.Arguments.Add("--project");
                options.Arguments.Add(spec.TargetPath);

                // Without --framework a multi-targeting project makes dotnet run ask which one to run, a prompt nobody
                // answers inside the pseudoterminal. The configuration must match the build, or --no-build finds no output.
                if (spec.Framework is { } framework)
                {
                    options.Arguments.Add("--framework");
                    options.Arguments.Add(framework);
                }

                options.Arguments.Add("--configuration");
                options.Arguments.Add(configuration);
                options.Arguments.Add("--");
                break;
        }

        foreach (var argument in spec.Arguments)
        {
            options.Arguments.Add(argument);
        }

        return (options, string.Join(' ', options.Arguments.Prepend(options.FileName).Select(Quote)));
    }

    private static string Quote(string argument)
        => argument.Length > 0 && !argument.Any(static c => char.IsWhiteSpace(c) || c == '"')
            ? argument
            : "\"" + argument.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    private static void RequireFile(string path)
    {
        if (!File.Exists(path))
        {
            throw InvalidParams($"'{path}' does not exist.");
        }
    }

    /// <summary>
    /// The arguments of the <c>dotnet build</c> that precedes <c>dotnet run --no-build</c>: only the selected target
    /// framework and configuration are built.
    /// </summary>
    internal static IReadOnlyList<string> BuildArguments(string project, string? framework, string configuration)
    {
        var arguments = new List<string> { "build", project, "-nologo" };
        if (framework is not null)
        {
            arguments.Add("--framework");
            arguments.Add(framework);
        }

        arguments.Add("--configuration");
        arguments.Add(configuration);

        // No build servers are left behind: MSBuild worker nodes and the Roslyn compiler server would outlive the build
        // holding its output pipes (and a minute or more of the host's memory).
        arguments.Add("-nodeReuse:false");
        arguments.Add("-p:UseSharedCompilation=false");
        return arguments;
    }

    private static async Task BuildProjectAsync(string project, string? framework, string configuration, CancellationToken cancellationToken)
    {
        var (exitCode, output) = await RunBuildAsync(project, framework, configuration, cancellationToken).ConfigureAwait(false);
        if (exitCode != 0)
        {
            throw new DiagnosticsProtocolException(
                DiagnosticsErrorCodes.Internal,
                $"dotnet build failed with exit code {exitCode}.{Environment.NewLine}{output}");
        }
    }

    /// <summary>
    /// Builds a project outside the terminal, so build output never shows up as the app's screen.
    /// </summary>
    internal static Task<(int ExitCode, string Tail)> RunBuildAsync(string project, string? framework, string configuration, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(DotnetLocator.Resolve())
        {
            WorkingDirectory = ProjectFramework.ProjectDirectory(project),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in BuildArguments(project, framework, configuration))
        {
            startInfo.ArgumentList.Add(argument);
        }

        return RunCapturedAsync(startInfo, BuildTimeout, "dotnet build", cancellationToken);
    }

    /// <summary>
    /// Runs a process with its output captured and returns when the <em>process</em> has exited, with the last lines of
    /// its output. Build servers (MSBuild worker nodes, the Roslyn compiler server) inherit the output pipes and outlive
    /// the build, so waiting for the end of the output would block until they exit. The readers get a short grace period
    /// after the exit to collect what the process itself wrote.
    /// </summary>
    internal static async Task<(int ExitCode, string Tail)> RunCapturedAsync(ProcessStartInfo startInfo, TimeSpan limit, string description, CancellationToken cancellationToken)
    {
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        startInfo.RedirectStandardInput = true;

        // dotnet writes UTF-8 to a pipe; the default would be the console's code page.
        startInfo.StandardOutputEncoding = Encoding.UTF8;
        startInfo.StandardErrorEncoding = Encoding.UTF8;
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"{description} did not start.");
        process.StandardInput.Close();

        var tail = new Queue<string>();
        async Task KeepAsync(StreamReader reader)
        {
            try
            {
                while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
                {
                    lock (tail)
                    {
                        tail.Enqueue(line);
                        if (tail.Count > OutputTailLines)
                        {
                            tail.Dequeue();
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // The pipe was closed under the reader.
            }
        }

        // Reading the streams ourselves keeps WaitForExitAsync from waiting for their end (BeginOutputReadLine would).
        var readers = Task.WhenAll(KeepAsync(process.StandardOutput), KeepAsync(process.StandardError));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(limit);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw new DiagnosticsProtocolException(DiagnosticsErrorCodes.Timeout, $"{description} did not finish within {limit.TotalMinutes} minutes.");
        }

        await Task.WhenAny(readers, Task.Delay(OutputGracePeriod, CancellationToken.None)).ConfigureAwait(false);
        lock (tail)
        {
            return (process.ExitCode, string.Join(Environment.NewLine, tail));
        }
    }

    private static async Task<PtyTerminal> StartTerminalAsync(PtyTerminalOptions options, CancellationToken cancellationToken)
    {
        try
        {
            return await PtyTerminal.StartAsync(options, cancellationToken).ConfigureAwait(false);
        }
        catch (PlatformNotSupportedException ex)
        {
            throw new DiagnosticsProtocolException(DiagnosticsErrorCodes.PtyUnsupported, ex.Message, ex);
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new DiagnosticsProtocolException(DiagnosticsErrorCodes.Internal, $"'{options.FileName}' could not be started: {ex.Message}", ex);
        }
    }

    private async Task WaitForFirstFrameAsync(CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        if (Spec.NoWait)
        {
            return;
        }

        var limit = timeout ?? TimeSpan.FromMilliseconds(Spec.TimeoutMs);
        try
        {
            await _terminal.WaitUntilAsync(static frame => frame.Sequence > 0, limit, "the first frame", cancellationToken).ConfigureAwait(false);
            NoteFirstFrame(_terminal.CurrentFrame);
        }
        catch (TerminalTimeoutException)
        {
            throw new DiagnosticsProtocolException(DiagnosticsErrorCodes.Timeout, $"'{Name}' drew nothing within {limit.TotalSeconds:0.###}s.");
        }
        catch (InvalidOperationException)
        {
            throw ProcessExited();
        }
    }

    private void WriteLedger()
    {
        DateTimeOffset startTime;
        try
        {
            using var process = Process.GetProcessById(_terminal.ProcessId);
            startTime = process.StartTime.ToUniversalTime();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Already gone: nothing for a later sweep to kill.
            return;
        }

        HostFiles.WriteAtomically(
            _ledgerFile,
            JsonSerializer.SerializeToUtf8Bytes(new SessionLedgerEntry(_terminal.ProcessId, startTime), HostJsonContext.Default.SessionLedgerEntry));
    }

    private void CheckCell(int x, int y)
    {
        if (x < 0 || y < 0 || x >= _terminal.Width || y >= _terminal.Height)
        {
            throw InvalidParams($"({x},{y}) is outside the {_terminal.Width}x{_terminal.Height} terminal.");
        }
    }

    // The app may register its endpoint until a moment after its first frame; before that, and during that moment,
    // a missing discovery file only means "not yet".
    private bool GraceElapsed()
    {
        NoteFirstFrame(_terminal.CurrentFrame);
        var at = Interlocked.Read(ref _firstFrameAt);
        return at != 0 && _time.GetElapsedTime(at) >= AppLayer.Grace;
    }

    private void NoteFirstFrame(TerminalFrame frame)
    {
        if (frame.Sequence > 0 && Interlocked.Read(ref _firstFrameAt) == 0)
        {
            Interlocked.CompareExchange(ref _firstFrameAt, _time.GetTimestamp(), 0);
        }
    }

    public override DiagnosticsProtocolException ProcessExited()
    {
        var lastErrors = _app.RecentErrors;
        var data = JsonSerializer.SerializeToElement(
            new ProcessExitedData(_terminal.ExitCode, OutputTail.From(_output), lastErrors.Count == 0 ? null : lastErrors),
            HostJsonContext.Default.ProcessExitedData);
        var code = _terminal.ExitCode is { } exitCode ? $" with exit code {exitCode}" : string.Empty;
        return new DiagnosticsProtocolException(DiagnosticsErrorCodes.ProcessExited, $"The process of '{Name}' has exited{code}.", errorData: data);
    }

    private Task<T> InputAsync<T>(Func<Task<T>> send, CancellationToken cancellationToken)
        => WithLockAsync(
            async () =>
            {
                if (_terminal.HasExited)
                {
                    throw ProcessExited();
                }

                try
                {
                    return await send().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException && _terminal.HasExited)
                {
                    throw ProcessExited();
                }
            },
            cancellationToken);

    private async Task<T> WithLockAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken)
    {
        await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await operation().ConfigureAwait(false);
        }
        finally
        {
            _operations.Release();
        }
    }
}
