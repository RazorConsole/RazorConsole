// Copyright (c) RazorConsole. All rights reserved.

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using RazorConsole.Cli.Host;
using RazorConsole.Core.Diagnostics.Protocol;

namespace RazorConsole.Cli.Dev;

/// <summary>
/// Keeps one app built and running in a session, and logs what happens to it. The dev console shows it.
/// </summary>
/// <remarks>
/// A change builds first and replaces the app only when the build succeeded, so a typing error does not take the running
/// app away. Windows locks the files of a running program, so there the app ends before the build. With hot reload,
/// <c>dotnet watch</c> builds, starts and updates the app, and this only reports it.
/// </remarks>
internal sealed partial class DevRunner
{
    private const int MaxEvents = 500;
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// How long after its build an app may take to register its endpoint, which hot reload needs.
    /// </summary>
    internal static readonly TimeSpan ConnectLimit = TimeSpan.FromSeconds(15);


    private readonly IDevHost _host;
    private readonly bool _haltBeforeBuild;
    private readonly DevHotReload? _hotReload;
    private readonly TimeProvider _time;
    private readonly Channel<IReadOnlyList<string>> _requests = Channel.CreateUnbounded<IReadOnlyList<string>>();
    private readonly CancellationTokenSource _quit = new();

    // Held while the app is replaced and while its state is read, so a replaced app is not reported as one that ended.
    private readonly SemaphoreSlim _app = new(1, 1);
    private readonly object _sync = new();
    private List<DevEvent> _events = [];
    private (int Width, int Height) _size;
    private bool _resized;
    private bool _halted;
    private bool _exitReported;
    private long _nextError;
    private long _nextOutput;
    private int? _appPid;
    private Func<CancellationToken, Task<DevBuild>>? _build;
    private WatchOutput? _watch;
    private long? _builtAt;
    private string? _ended;

    /// <param name="host">Runs the session.</param>
    /// <param name="build">Builds the app, or <see langword="null"/> for one that is already built.</param>
    /// <param name="size">The app's terminal size.</param>
    /// <param name="haltBeforeBuild">Whether a running app must end before its files can be replaced.</param>
    /// <param name="time">The clock of the log.</param>
    /// <param name="hotReload">For a session that <c>dotnet watch</c> runs the app in, instead of
    /// <paramref name="build"/>.</param>
    public DevRunner(IDevHost host, Func<CancellationToken, Task<DevBuild>>? build, (int Width, int Height) size, bool haltBeforeBuild, TimeProvider time, DevHotReload? hotReload = null)
    {
        _host = host;
        _build = build;
        _size = size;
        _haltBeforeBuild = haltBeforeBuild;
        _time = time;
        _hotReload = hotReload;
        _watch = hotReload?.Output;
    }

    /// <summary>
    /// Raised on any thread when <see cref="State"/>, <see cref="Session"/> or <see cref="Events"/> changed.
    /// </summary>
    public event Action? Changed;

    public DevState State { get; private set; } = DevState.Building;

    /// <summary>
    /// The session, once it has started.
    /// </summary>
    public SessionInfo? Session { get; private set; }

    /// <summary>
    /// Whether there is an app to show; during a build, the one that is about to be replaced.
    /// </summary>
    public bool AppRuns => State != DevState.NotRunning && Session is { Exited: false } && (_watch is null || _appPid is not null);

    /// <summary>
    /// The log, oldest first. The list never changes; a new entry makes a new list.
    /// </summary>
    public IReadOnlyList<DevEvent> Events
    {
        get
        {
            lock (_sync)
            {
                return _events;
            }
        }
    }

    /// <summary>
    /// Runs the app until <see cref="Quit"/> or until its session is stopped from elsewhere.
    /// </summary>
    /// <returns>Why it ended by itself, or <see langword="null"/> after <see cref="Quit"/>.</returns>
    public async Task<string?> RunAsync(CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _quit.Token);
        var polling = PollAsync(stop.Token);
        try
        {
            await UpdateAsync(stop.Token).ConfigureAwait(false);
            while (true)
            {
                var files = new List<string>(await _requests.Reader.ReadAsync(stop.Token).ConfigureAwait(false));
                Drain(files);
                if (files.Count > 0)
                {
                    Log("change", DevEventLevel.Info, Describe(files));
                }

                await UpdateAsync(stop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }

        await polling.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        return _ended;
    }

    /// <summary>
    /// Builds and starts the app again because files changed.
    /// </summary>
    public void Update(IReadOnlyList<string> files) => _requests.Writer.TryWrite(files);

    /// <summary>
    /// Builds and starts the app again.
    /// </summary>
    public void Restart() => Update([]);

    /// <summary>
    /// Gives the app's terminal another size.
    /// </summary>
    public void Resize(int width, int height)
    {
        lock (_sync)
        {
            _resized |= _size != (width, height);
            _size = (width, height);
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _events = [];
        }

        Changed?.Invoke();
    }

    public void Quit() => _quit.Cancel();

    /// <summary>
    /// Adds an entry to the log.
    /// </summary>
    public void Log(string source, DevEventLevel level, string message, string? detail = null)
    {
        var entry = new DevEvent(_time.GetLocalNow(), source, level, message, detail);
        lock (_sync)
        {
            _events = [.. _events.Skip(Math.Max(0, _events.Count + 1 - MaxEvents)), entry];
        }

        Changed?.Invoke();
    }

    private async Task UpdateAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (_build is not null && !await BuildAsync(_build, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            // Newer changes arrived during the build: build those instead of starting an app that is replaced at once.
            if (_build is not null && _requests.Reader.TryPeek(out _))
            {
                return;
            }

            await StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DiagnosticsProtocolException ex)
        {
            Log("app", DevEventLevel.Error, "could not be started", ex.Message);
            SetState(DevState.NotRunning);
        }
    }

    private async Task<bool> BuildAsync(Func<CancellationToken, Task<DevBuild>> build, CancellationToken cancellationToken)
    {
        SetState(DevState.Building);
        if (_haltBeforeBuild && Session is not null && !_halted)
        {
            await _app.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await _host.HaltAsync(cancellationToken).ConfigureAwait(false);
                _halted = true;
            }
            finally
            {
                _app.Release();
            }
        }

        var started = _time.GetTimestamp();
        var result = await build(cancellationToken).ConfigureAwait(false);
        var seconds = _time.GetElapsedTime(started).TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture);
        if (result.Succeeded)
        {
            Log("build", DevEventLevel.Success, $"succeeded ({seconds}s)");
            return true;
        }

        var stillRuns = Session is not null && !_halted && !_exitReported;
        Log("build", DevEventLevel.Error, stillRuns ? $"failed ({seconds}s); the app still runs the previous build" : $"failed ({seconds}s)", result.Output);
        SetState(stillRuns ? DevState.Running : DevState.NotRunning);
        return false;
    }

    private async Task StartAsync(CancellationToken cancellationToken)
    {
        await _app.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var restart = Session is not null;
            var (width, height) = TakeSize();
            var session = restart
                ? await _host.RestartAsync(cancellationToken).ConfigureAwait(false)
                // Not cancelled halfway: whoever stops the session must know that it exists.
                : await _host.StartAsync(width, height, CancellationToken.None).ConfigureAwait(false);
            Adopt(session with { Ui = session.Ui ?? Session?.Ui });
            if (restart && (session.Width, session.Height) != (width, height))
            {
                await ResizeAppAsync(width, height, cancellationToken).ConfigureAwait(false);
            }

            if (_watch is not null)
            {
                // The app comes later, and is reported when it is there.
                _appPid = null;
                _builtAt = null;
                Log("build", DevEventLevel.Info, "dotnet watch builds and starts the app");
                SetState(DevState.Building);
                return;
            }

            Log("app", DevEventLevel.Success, $"{(restart ? "restarted" : "started")} (pid {session.Pid})");
        }
        finally
        {
            _app.Release();
        }

        SetState(DevState.Running);
    }

    private async Task PollAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(PollInterval, _time);
        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
        {
            if (Session is null)
            {
                continue;
            }

            await _app.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (!await ObserveAsync(cancellationToken).ConfigureAwait(false))
                {
                    _ended = "The session was stopped.";
                    await _quit.CancelAsync().ConfigureAwait(false);
                    return;
                }
            }
            catch (DiagnosticsProtocolException)
            {
                // The app or the host is busy or going away; the next look tells which.
            }
            finally
            {
                _app.Release();
            }
        }
    }

    // Returns false when the session is gone.
    private async Task<bool> ObserveAsync(CancellationToken cancellationToken)
    {
        if (await _host.FindAsync(cancellationToken).ConfigureAwait(false) is not { } session)
        {
            return false;
        }

        if (_watch is not null)
        {
            Session = session;
            await ObserveWatchAsync(_watch, session, cancellationToken).ConfigureAwait(false);
            if (WhyNoHotReload(session) is { } reason)
            {
                await LeaveHotReloadAsync(reason, cancellationToken).ConfigureAwait(false);
                return true;
            }

            Changed?.Invoke();
        }
        else if (session.StartedAt != Session!.StartedAt)
        {
            Log("app", DevEventLevel.Success, $"restarted from elsewhere (pid {session.Pid})");
            Adopt(session);
            SetState(DevState.Running);
        }
        else if (session != Session)
        {
            Session = session;
            Changed?.Invoke();
        }

        if (session.Exited)
        {
            if (!_exitReported && !_halted)
            {
                _exitReported = true;
                Log("app", session.ExitCode is null or 0 ? DevEventLevel.Info : DevEventLevel.Error, ExitMessage(session.ExitCode), await ReadExitAsync(cancellationToken).ConfigureAwait(false));
                SetState(DevState.NotRunning);
            }

            return true;
        }

        if (TakeResize() is { } size)
        {
            await ResizeAppAsync(size.Width, size.Height, cancellationToken).ConfigureAwait(false);
        }

        if (session.AppLayer is { Connected: true })
        {
            var errors = await _host.ErrorsAsync(_nextError, cancellationToken).ConfigureAwait(false);
            _nextError = errors.Next;
            foreach (var error in errors.Errors)
            {
                Log("error", DevEventLevel.Error, Describe(error.Type, error.Message, error.Stack));
            }
        }

        return true;
    }

    // Only the first process tells: one that connected supports it, and later ones are the same app.
    private string? WhyNoHotReload(SessionInfo session)
        => _appPid is not null || session.Exited ? null
            : session.AppLayer is { Connected: true } ? "its version of RazorConsole does not support hot reload in dev"
            : _builtAt is { } built && _time.GetElapsedTime(built) >= ConnectLimit ? "it has no diagnostics endpoint, which hot reload needs"
            : null;

    // The app draws nothing that the session could show, so it gets a terminal, and is built and started again on changes.
    private async Task LeaveHotReloadAsync(string reason, CancellationToken cancellationToken)
    {
        Log("reload", DevEventLevel.Info, $"off: {reason}; the app restarts on each change instead");
        await _host.LeaveHotReloadAsync(cancellationToken).ConfigureAwait(false);
        _watch = null;
        _build = _hotReload!.Build;
        Session = null;
        _nextOutput = 0;
        _hotReload.WatchFiles();
        SetState(DevState.Building);
        Restart();
    }

    private async Task ObserveWatchAsync(WatchOutput watch, SessionInfo session, CancellationToken cancellationToken)
    {
        var output = await _host.OutputAsync(_nextOutput, cancellationToken).ConfigureAwait(false);
        _nextOutput = output.Next;
        foreach (var (kind, text) in watch.Read(output.Data))
        {
            switch (kind)
            {
                case WatchEventKind.Changed:
                    Log("change", DevEventLevel.Info, Describe([.. text.Split(", ")]));
                    break;
                case WatchEventKind.Applied:
                    Log("reload", DevEventLevel.Success, $"applied in {text}");
                    break;
                case WatchEventKind.CompilationFailed:
                    Log("reload", DevEventLevel.Error, "does not compile; the app still runs the previous code", text);
                    break;
                case WatchEventKind.Built:
                    _builtAt = _time.GetTimestamp();
                    break;
                case WatchEventKind.BuildFailed:
                    Log("build", DevEventLevel.Error, "failed; it builds again on the next change", text);
                    SetState(DevState.NotRunning);
                    break;
                case WatchEventKind.Restarting:
                    Log("reload", DevEventLevel.Info, "this change needs a restart");
                    SetState(DevState.Building);
                    break;
                case WatchEventKind.AppExited:
                    _builtAt = null;
                    Log("app", DevEventLevel.Info, $"{char.ToLowerInvariant(text[0])}{text[1..]}; it starts again on the next change or with r");
                    SetState(DevState.NotRunning);
                    break;
                case WatchEventKind.AppOutput:
                    Log("output", DevEventLevel.Info, text);
                    break;
                default:
                    Log("watch", DevEventLevel.Error, text);
                    if (_appPid is null)
                    {
                        SetState(DevState.NotRunning);
                    }

                    break;
            }
        }

        if (session.AppLayer is { Connected: true, RemoteTerminal: true, Pid: { } pid } && pid != _appPid)
        {
            Log("app", DevEventLevel.Success, $"{(_appPid is null ? "started" : "restarted")} (pid {pid})");
            _appPid = pid;
            _nextError = 0;
            SetState(DevState.Running);
        }
    }

    private async Task ResizeAppAsync(int width, int height, CancellationToken cancellationToken)
    {
        try
        {
            await _host.ResizeAsync(width, height, cancellationToken).ConfigureAwait(false);
        }
        catch (DiagnosticsProtocolException)
        {
            // The next look tries again.
            lock (_sync)
            {
                _resized = true;
            }

            throw;
        }

        Session = Session! with { Width = width, Height = height };
        Changed?.Invoke();
    }

    private static string ExitMessage(int? exitCode)
        => (exitCode is { } code ? $"exited with code {code}" : "exited") + "; it starts again on the next change or with r";

    // What the app said before it ended: the errors it caught and the end of its output.
    private async Task<string?> ReadExitAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _host.ErrorsAsync(_nextError, cancellationToken).ConfigureAwait(false);
        }
        catch (DiagnosticsProtocolException ex) when (ex is { Code: DiagnosticsErrorCodes.ProcessExited, ErrorData: { } data })
        {
            var exit = data.Deserialize(HostJsonContext.Default.ProcessExitedData);
            var errors = (exit?.LastErrors ?? [])
                .Select(static error => error.Deserialize(DiagnosticsJsonContext.Default.ErrorResult))
                .OfType<ErrorResult>()
                .Where(error => error.Seq >= _nextError)
                .Select(static error => Describe(error.Type, error.Message, error.Stack));
            return string.Join('\n', exit?.OutputTail is { } tail ? errors.Append(tail) : errors) is { Length: > 0 } text ? text : null;
        }

        return null;
    }

    private void Adopt(SessionInfo session)
    {
        Session = session;
        _halted = false;
        _exitReported = false;
        _nextError = 0;
    }

    private void SetState(DevState state)
    {
        State = state;
        Changed?.Invoke();
    }

    private (int Width, int Height) TakeSize()
    {
        lock (_sync)
        {
            _resized = false;
            return _size;
        }
    }

    private (int Width, int Height)? TakeResize()
    {
        lock (_sync)
        {
            return _resized ? TakeSize() : null;
        }
    }

    private void Drain(List<string> files)
    {
        while (_requests.Reader.TryRead(out var more))
        {
            files.AddRange(more);
        }
    }

    private static string Describe(List<string> files)
    {
        var names = files.Select(static file => Path.GetFileName(file)).Distinct(StringComparer.Ordinal).ToList();
        return names.Count <= 3 ? string.Join(", ", names) : $"{names[0]}, {names[1]} and {names.Count - 2} more files";
    }

    /// <summary>
    /// An error in one line, with the place it comes from when the stack names a source file.
    /// </summary>
    internal static string Describe(string type, string message, string stack)
    {
        var text = $"{type[(type.LastIndexOf('.') + 1)..]}: {message.ReplaceLineEndings(" ")}";
        return SourceLine().Match(stack) is { Success: true } match
            ? $"{text} ({Path.GetFileName(match.Groups[1].Value.Replace('\\', '/'))}:{match.Groups[2].Value})"
            : text;
    }

    [GeneratedRegex(@" in (.+):line (\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex SourceLine();
}
