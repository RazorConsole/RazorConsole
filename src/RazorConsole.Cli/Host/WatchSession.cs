// Copyright (c) RazorConsole. All rights reserved.

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using RazorConsole.Cli.Operations;
using RazorConsole.Core.Diagnostics;
using RazorConsole.Core.Diagnostics.Protocol;
using RazorConsole.Core.Rendering;

namespace RazorConsole.Cli.Host;

/// <summary>
/// A project the host runs under <c>dotnet watch</c>, which updates the running app when files change.
/// </summary>
/// <remarks>
/// <para>
/// <c>dotnet watch</c> reads the terminal it runs in and writes to it, so neither it nor the app gets one. The app uses a
/// <see cref="RemoteTerminal"/>: its frames, its input and its size all go through its diagnostics endpoint, like those
/// of an app the host is attached to. What <c>dotnet watch</c> and the app print is this session's output.
/// </para>
/// <para>
/// <c>dotnet watch</c> starts the app again for changes it cannot apply. The token finds the new process, and the
/// session goes on with it.
/// </para>
/// </remarks>
internal sealed class WatchSession : AttachSession
{
    public new const string SessionKind = "watch";

    private static readonly TimeSpan FollowInterval = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan ExitLimit = TimeSpan.FromSeconds(5);

    private readonly StartParams _spec;
    private readonly string _ledgerFile;
    private readonly string _stateDirectory;
    private readonly string _token;
    private readonly string _command;
    private readonly OutputRing _output = new();
    private readonly SessionRecorder _recorder;
    private readonly CancellationTokenSource _disposed = new();
    private readonly object _sync = new();
    private Process _watch;
    private Task _following = Task.CompletedTask;
    private DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private int _appPid;
    private (int Width, int Height) _startSize;
    private (int Width, int Height) _size;
    private int _stopped;

    private WatchSession(string name, StartParams spec, string ledgerFile, string stateDirectory, string token, SessionRecorder recorder)
        : base(name, Command(spec), () => AppPairing.Locate(stateDirectory, token, fallbackPid: null), graceElapsed: false, recorder)
    {
        _recorder = recorder;
        _spec = spec;
        _ledgerFile = ledgerFile;
        _stateDirectory = stateDirectory;
        _token = token;
        _command = Command(spec);
        _size = (spec.Width, spec.Height);
        _watch = StartWatch();
    }

    public override string Kind => SessionKind;

    public override bool HasExited => _watch.HasExited;

    public override int? ExitCode => _watch.HasExited ? _watch.ExitCode : null;

    public override SessionInfo Info
    {
        get
        {
            lock (_sync)
            {
                return new SessionInfo(
                    Name,
                    SessionKind,
                    _appPid == 0 ? _watch.Id : _appPid,
                    _size.Width,
                    _size.Height,
                    _command,
                    _startedAt,
                    HasExited,
                    ExitCode,
                    App.Describe(),
                    _spec.Framework,
                    _spec.Configuration);
            }
        }
    }

    public static WatchSession Start(string name, StartParams spec, string ledgerFile, string stateDirectory, TimeProvider time)
    {
        if (spec.TargetKind != StartTargetKind.Project)
        {
            throw new DiagnosticsProtocolException(DiagnosticsErrorCodes.InvalidParams, "Hot reload needs a project.");
        }

        WatchSession session;
        var recorder = new SessionRecorder(spec.Width, spec.Height, time);
        try
        {
            session = new WatchSession(name, spec, ledgerFile, stateDirectory, AppPairing.NewToken(), recorder);
        }
        catch
        {
            recorder.Dispose();
            throw;
        }

        // Follows the screen from now on, for the recorder.
        session.OpenMirror();
        session._following = Task.Run(session.FollowAppAsync);
        return session;
    }

    public override bool Runs(DiagnosticsDiscoveryInfo app) => string.Equals(app.SessionToken, _token, StringComparison.Ordinal);

    public OutputResult Output(long? since, int? maxBytes)
    {
        var (offset, next, data) = _output.Read(since, maxBytes ?? OutputRing.MaxReadBytes);
        return new OutputResult(offset, next, data);
    }

    public override Task<RecordResult> RecordAsync(RecordParams parameters, CancellationToken cancellationToken)
        => _recorder.RecordAsync(Name, _stateDirectory, parameters, cancellationToken);

    /// <summary>
    /// Ends <c>dotnet watch</c> and the app, and starts both again.
    /// </summary>
    public async Task RestartAsync()
    {
        await EndWatchAsync().ConfigureAwait(false);
        await App.ResetAsync().ConfigureAwait(false);
        lock (_sync)
        {
            _appPid = 0;
            _startedAt = DateTimeOffset.UtcNow;
            _watch = StartWatch();
        }
    }

    public async Task<ResizeResult> ResizeAsync(int width, int height, CancellationToken cancellationToken)
    {
        bool runs;
        lock (_sync)
        {
            _size = (width, height);
            runs = _appPid != 0;
        }

        // An app that is still starting gets the size once it is there.
        if (runs)
        {
            await ResizeAppAsync(width, height, cancellationToken).ConfigureAwait(false);
        }

        return new ResizeResult(width, height);
    }

    // Unlike the app of an attached session, this one is the host's to end.
    public override async Task<StopResult> StopAsync(TimeSpan timeout)
    {
        await DisposeAsync().ConfigureAwait(false);
        return new StopResult(null, false);
    }

    public override async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0)
        {
            return;
        }

        await _disposed.CancelAsync().ConfigureAwait(false);
        await _following.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await EndWatchAsync().ConfigureAwait(false);
        await base.DisposeAsync().ConfigureAwait(false);
        _recorder.Dispose();
        HostFiles.TryDelete(_ledgerFile);
    }

    public override DiagnosticsProtocolException ProcessExited()
        => new(
            DiagnosticsErrorCodes.ProcessExited,
            $"dotnet watch of '{Name}' has exited with code {ExitCode}.",
            errorData: JsonSerializer.SerializeToElement(
                new ProcessExitedData(ExitCode, OutputTail.From(_output)),
                HostJsonContext.Default.ProcessExitedData));

    protected override Task<(int Width, int Height)> ScreenSizeAsync(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            return Task.FromResult(_size);
        }
    }

    internal static IReadOnlyList<string> Arguments(StartParams spec)
    {
        var arguments = new List<string> { "watch", "--non-interactive", "--project", spec.TargetPath, "run" };
        if (spec.Framework is { } framework)
        {
            arguments.AddRange(["--framework", framework]);
        }

        arguments.AddRange(["--configuration", spec.Configuration ?? "Debug", "--", .. spec.Arguments]);
        return arguments;
    }

    private static string Command(StartParams spec) => string.Join(' ', Arguments(spec).Prepend("dotnet").Select(PtySession.Quote));

    private Process StartWatch()
    {
        _startSize = _size;
        var startInfo = new ProcessStartInfo(DotnetLocator.Resolve())
        {
            WorkingDirectory = _spec.WorkingDirectory ?? ProjectFramework.ProjectDirectory(_spec.TargetPath),
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in Arguments(_spec))
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment[DiagnosticsEndpointService.SessionTokenEnvironmentVariableName] = _token;

        // WatchOutput reads its messages.
        startInfo.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
        startInfo.Environment["RAZORCONSOLE_CLI_HOME"] = _stateDirectory;
        startInfo.Environment[RemoteTerminal.EnvironmentVariableName] = string.Create(CultureInfo.InvariantCulture, $"{_size.Width}x{_size.Height}");
        foreach (var (name, value) in _spec.Environment)
        {
            startInfo.Environment[name] = value;
        }

        var watch = Process.Start(startInfo) ?? throw new InvalidOperationException("dotnet watch did not start.");
        watch.StandardInput.Close();
        _ = KeepAsync(watch.StandardOutput);
        _ = KeepAsync(watch.StandardError);
        HostFiles.WriteAtomically(
            _ledgerFile,
            JsonSerializer.SerializeToUtf8Bytes(new SessionLedgerEntry(watch.Id, watch.StartTime.ToUniversalTime()), HostJsonContext.Default.SessionLedgerEntry));
        return watch;
    }

    private async Task KeepAsync(StreamReader reader)
    {
        try
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                _output.Append(line + "\n");
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
        }
    }

    private async Task EndWatchAsync()
    {
        var watch = _watch;
        try
        {
            if (!watch.HasExited)
            {
                // The app is a child of a child: ending only the process that was started would leave it running.
                watch.Kill(entireProcessTree: true);
                await watch.WaitForExitAsync().WaitAsync(ExitLimit).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException or TimeoutException)
        {
        }
    }

    // Notices each process dotnet watch starts, and gives it the terminal's current size: its environment still has the
    // one that dotnet watch was started with.
    private async Task FollowAppAsync()
    {
        while (true)
        {
            await Task.Delay(FollowInterval, _disposed.Token).ConfigureAwait(false);
            if (AppPairing.Locate(_stateDirectory, _token, fallbackPid: null) is not { } app)
            {
                continue;
            }

            (int Width, int Height) size;
            bool resize;
            lock (_sync)
            {
                if (app.Pid == _appPid)
                {
                    continue;
                }

                _appPid = app.Pid;
                _startedAt = app.ProcessStartTime;
                size = _size;
                resize = size != _startSize;
            }

            if (resize)
            {
                try
                {
                    await ResizeAppAsync(size.Width, size.Height, _disposed.Token).ConfigureAwait(false);
                }
                catch (DiagnosticsProtocolException)
                {
                    // It ended already; the next one gets the size.
                }
            }
        }
    }

    private Task ResizeAppAsync(int width, int height, CancellationToken cancellationToken)
        => App.CallAsync(
            DiagnosticsAppMethods.Resize,
            new TerminalSizeData(width, height),
            DiagnosticsJsonContext.Default.TerminalSizeData,
            DiagnosticsJsonContext.Default.TerminalSizeData,
            DefaultAppTimeout,
            cancellationToken);
}
