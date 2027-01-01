// Copyright (c) RazorConsole. All rights reserved.

using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RazorConsole.Cli.Dev;
using RazorConsole.Cli.Host;
using RazorConsole.Core.Diagnostics.Protocol;
using RazorConsole.Testing;

namespace RazorConsole.Tests.Cli;

/// <summary>
/// The dev loop builds, starts and restarts the app and logs what happens to it, and the dev console shows that.
/// </summary>
public sealed class DevRunnerTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Change_RebuildsAndRestarts_InTheSameSession()
    {
        await using var dev = new Dev();
        await dev.UntilAsync("started (pid 1)");

        dev.Runner.Update(["/src/Counter.razor"]);
        await dev.UntilAsync("restarted (pid 2)");

        dev.Host.Calls.ShouldBe(["build", "start 100x30", "build", "restart"]);
        dev.Runner.Events.ShouldContain(static entry => entry.Source == "change" && entry.Message == "Counter.razor");
        dev.Runner.State.ShouldBe(DevState.Running);
    }

    [Fact]
    public async Task FailedBuild_KeepsTheRunningApp()
    {
        await using var dev = new Dev();
        await dev.UntilAsync("started (pid 1)");

        dev.Build = new DevBuild(false, "Counter.razor(3,5): error CS0103: no such name");
        dev.Runner.Restart();
        var failure = await dev.UntilAsync("the app still runs the previous build");

        failure.Detail.ShouldBe("Counter.razor(3,5): error CS0103: no such name");
        dev.Host.Calls.ShouldBe(["build", "start 100x30", "build"]);
        await dev.UntilAsync(static runner => runner.State == DevState.Running);
    }

    [Fact]
    public async Task FailedFirstBuild_StartsTheAppAfterTheNextChange()
    {
        await using var dev = new Dev(static dev => dev.Build = new DevBuild(false));
        await dev.UntilAsync("failed (");
        await dev.UntilAsync(static runner => runner.State == DevState.NotRunning);
        dev.Runner.Session.ShouldBeNull();

        dev.Build = new DevBuild(true);
        dev.Runner.Update(["/src/Program.cs"]);
        await dev.UntilAsync("started (pid 1)");
    }

    [Fact]
    public async Task HaltBeforeBuild_EndsTheAppFirst_AndDoesNotReportItAsAnExit()
    {
        await using var dev = new Dev(haltBeforeBuild: true);
        await dev.UntilAsync("started (pid 1)");

        dev.Runner.Restart();
        await dev.UntilAsync("restarted (pid 2)");

        dev.Host.Calls.ShouldBe(["build", "start 100x30", "halt", "build", "restart"]);
        dev.Runner.Events.ShouldNotContain(static entry => entry.Message.Contains("exited"));
    }

    [Fact]
    public async Task BuiltApp_RestartsWithoutABuild()
    {
        await using var dev = new Dev(builds: false);
        await dev.UntilAsync("started (pid 1)");

        dev.Runner.Restart();
        await dev.UntilAsync("restarted (pid 2)");

        dev.Host.Calls.ShouldBe(["start 100x30", "restart"]);
    }

    [Fact]
    public async Task Errors_AreLoggedOnce_WithTheirSourceLine()
    {
        await using var dev = new Dev();
        await dev.UntilAsync("started (pid 1)");

        dev.Host.Errors.Add(new ErrorResult(0, default, "render", "System.InvalidOperationException", "first", "   at A.B() in /src/Counter.razor:line 12"));
        await dev.UntilAsync("InvalidOperationException: first (Counter.razor:12)");
        dev.Host.Errors.Add(new ErrorResult(1, default, "render", "System.Exception", "second", string.Empty));
        await dev.UntilAsync("Exception: second");

        dev.Runner.Events.Count(static entry => entry.Source == "error").ShouldBe(2);
    }

    [Fact]
    public async Task Crash_ShowsTheOutput_AndTheSessionStays()
    {
        await using var dev = new Dev();
        await dev.UntilAsync("started (pid 1)");

        dev.Host.Exit(134, "Unhandled exception.");
        var exit = await dev.UntilAsync("exited with code 134");

        exit.Level.ShouldBe(DevEventLevel.Error);
        exit.Detail.ShouldBe("Unhandled exception.");
        await dev.UntilAsync(static runner => runner.State == DevState.NotRunning);

        dev.Runner.Restart();
        await dev.UntilAsync("restarted (pid 2)");
        dev.Runner.Events.Count(static entry => entry.Message.StartsWith("exited", StringComparison.Ordinal)).ShouldBe(1);
    }

    [Fact]
    public async Task Resize_ReachesTheApp()
    {
        await using var dev = new Dev();
        await dev.UntilAsync("started (pid 1)");

        dev.Runner.Resize(70, 20);

        await dev.UntilAsync(static runner => runner.Session is { Width: 70, Height: 20 });
        dev.Host.Calls.Count(static call => call == "resize 70x20").ShouldBe(1);
    }

    [Fact]
    public async Task Resize_IsTriedAgain_WhenTheHostDidNotAnswer()
    {
        await using var dev = new Dev();
        await dev.UntilAsync("started (pid 1)");
        dev.Host.FailNextResize = true;

        dev.Runner.Resize(70, 20);

        await dev.UntilAsync(static runner => runner.Session is { Width: 70, Height: 20 });
        dev.Host.Calls.Count(static call => call == "resize 70x20").ShouldBe(2);
    }

    [Fact]
    public async Task SessionStoppedElsewhere_EndsTheLoop()
    {
        await using var dev = new Dev();
        await dev.UntilAsync("started (pid 1)");

        dev.Host.Remove();

        (await dev.Running.WaitAsync(Limit, Token)).ShouldBe("The session was stopped.");
    }

    [Fact]
    public async Task HotReload_ReportsWhatDotnetWatchDoes()
    {
        await using var dev = new Dev(hotReload: true);
        await dev.UntilAsync("dotnet watch builds and starts the app");

        dev.Host.Output += "Build succeeded.\nTime Elapsed 00:00:01\n";
        dev.Host.Connect(new AppLayerInfo(true, 7, RemoteTerminal: true));
        await dev.UntilAsync("started (pid 7)");
        dev.Host.Output += "dotnet watch ⌚ File updated: ./Counter.razor\ndotnet watch 🔥 C# and Razor changes applied in 20ms.\n";
        await dev.UntilAsync("applied in 20ms");

        dev.Host.Calls.ShouldBe(["start 100x30"]);
        dev.WatchesFiles.ShouldBeFalse();
    }

    [Fact]
    public async Task HotReload_OfAnAppThatCannotDoIt_RestartsOnChangesInstead()
    {
        await using var dev = new Dev(hotReload: true);
        await dev.UntilAsync("dotnet watch builds and starts the app");

        dev.Host.Connect(new AppLayerInfo(true, 7));
        await dev.UntilAsync("does not support hot reload");
        await dev.UntilAsync("started (pid 1)");
        dev.WatchesFiles.ShouldBeTrue();

        dev.Runner.Update(["/src/Counter.razor"]);
        await dev.UntilAsync("restarted (pid 2)");
        dev.Host.Calls.ShouldBe(["start 100x30", "leave", "build", "start 100x30", "build", "restart"]);
        dev.Running.IsCompleted.ShouldBeFalse();
    }

    [Fact]
    public async Task HotReload_OfAnAppThatNeverConnects_RestartsOnChangesInstead()
    {
        var time = new LaterTime();
        await using var dev = new Dev(hotReload: true, time: time);
        await dev.UntilAsync("dotnet watch builds and starts the app");
        dev.Host.Output = "Build succeeded.\nTime Elapsed 00:00:01\n";

        // The build's end is seen first, then that the limit has passed since.
        while (!dev.Host.Calls.Contains("leave"))
        {
            time.Advance(DevRunner.ConnectLimit);
            await Task.Delay(20, Token);
        }

        await dev.UntilAsync("it has no diagnostics endpoint");
        await dev.UntilAsync("started (pid 1)");
    }

    [Fact]
    public async Task Quit_EndsTheLoop_AndLeavesTheSessionToTheCaller()
    {
        await using var dev = new Dev();
        await dev.UntilAsync("started (pid 1)");

        dev.Runner.Quit();

        (await dev.Running.WaitAsync(Limit, Token)).ShouldBeNull();
        dev.Runner.Session.ShouldNotBeNull();
    }

    [Fact]
    public async Task Console_ShowsTheApp_AndActsOnKeys()
    {
        await using var dev = new Dev();
        await dev.UntilAsync(static runner => runner.Session?.Ui is not null);
        var opened = new List<string>();
        var shown = 0;
        await using var terminal = await HeadlessTerminal.StartAsync<DevConsole>(
            new HeadlessTerminalOptions
            {
                Width = 60,
                Height = 12,
                ConfigureServices = services => services
                    .AddSingleton(dev.Runner)
                    .AddSingleton(new DevConsoleOptions("MyApp", "myapp", FollowsSize: true, opened.Add, () => shown++, EscapeKey.Default)),
            },
            Token);

        var frame = await terminal.WaitUntilAsync(static frame => frame.ScreenText.Contains("running") && frame.ScreenText.Contains("started (pid 1)"), cancellationToken: Token);
        frame.ScreenText.ShouldContain("MyApp (net10.0, Debug)");
        frame.ScreenText.ShouldContain("http://127.0.0.1:1/?t=x#myapp");
        frame.ScreenText.ShouldContain("Session  myapp · 100×30");

        await terminal.TypeAsync("o", Token);
        opened.ShouldBe(["http://127.0.0.1:1/?t=x#myapp"]);

        frame.ScreenText.ShouldContain("[v] show app (Ctrl+] returns)");
        await terminal.TypeAsync("v", Token);
        shown.ShouldBe(1);

        await terminal.TypeAsync("r", Token);
        await terminal.WaitForTextAsync("restarted (pid 2)", cancellationToken: Token);

        await terminal.ResizeAsync(64, 14, Token);
        await terminal.WaitForTextAsync("64×14", cancellationToken: Token);

        await terminal.TypeAsync("c", Token);
        await terminal.WaitUntilAsync(static frame => !frame.ScreenText.Contains("restarted"), cancellationToken: Token);

        await terminal.TypeAsync("q", Token);
        await dev.Running.WaitAsync(Limit, Token);
    }

    [Fact]
    public async Task Console_ScrollsTheLog_AndStaysThereWhenLinesArrive()
    {
        var runner = new DevRunner(new FakeHost(), null, (80, 24), haltBeforeBuild: false, TimeProvider.System);
        for (var i = 1; i <= 20; i++)
        {
            runner.Log("app", DevEventLevel.Info, $"line {i:00}");
        }

        await using var terminal = await HeadlessTerminal.StartAsync<DevConsole>(
            new HeadlessTerminalOptions
            {
                Width = 60,
                Height = 10,
                ConfigureServices = services => services
                    .AddSingleton(runner)
                    .AddSingleton(new DevConsoleOptions("MyApp", "myapp", FollowsSize: false, static _ => { }, static () => { }, EscapeKey.Default)),
            },
            Token);
        (await terminal.WaitForTextAsync("line 20", cancellationToken: Token)).ScreenText.ShouldNotContain("line 15");

        await terminal.SendKeyAsync(ConsoleKey.UpArrow, cancellationToken: Token);
        (await terminal.WaitForTextAsync("line 15", cancellationToken: Token)).ScreenText.ShouldNotContain("line 20");

        runner.Log("app", DevEventLevel.Info, "line 21");
        (await terminal.WaitForTextAsync("2 newer lines", cancellationToken: Token)).ScreenText.ShouldContain("line 15");

        await terminal.SendKeyAsync(ConsoleKey.End, cancellationToken: Token);
        await terminal.WaitForTextAsync("line 21", cancellationToken: Token);
    }

    [Fact]
    public void Wrap_CountsCells_AndDropsControlCharacters()
    {
        DevLog.Wrap("ab\u001b[1mcd\nx", 4).ShouldBe(["ab[1", "mcd", "x"]);
        DevLog.Wrap("你好吗", 4).ShouldBe(["你好", "吗"]);
        DevLog.Wrap(string.Empty, 4).ShouldBeEmpty();
    }

    [Fact]
    public void Flow_UsesAsManyLinesAsItNeeds()
        => DevLog.Flow(["[v] show", "[r] restart", "[q] quit"], 21).ShouldBe(["[v] show  [r] restart", "[q] quit"]);

    [Fact]
    public void BuildErrors_AreListedOnce_WithoutTheProject()
    {
        var root = Path.Combine(Path.GetTempPath(), "app");
        var error = $"{Path.Combine(root, "Counter.razor")}(3,5): error CS0103: no such name [{Path.Combine(root, "App.csproj")}::TargetFramework=net10.0]";

        DevBuild.Errors($"Restore complete\n{error}\n\nBuild FAILED.\n  {error}\n    1 Error(s)", root)
            .ShouldBe("Counter.razor(3,5): error CS0103: no such name");
        DevBuild.Errors("something else went wrong\n", root).ShouldBe("something else went wrong");
    }

    // Timers run as usual; only the clock can be moved on.
    private sealed class LaterTime : TimeProvider
    {
        private long _ahead;

        public void Advance(TimeSpan time) => Interlocked.Add(ref _ahead, (long)(time.TotalSeconds * TimestampFrequency));

        public override long GetTimestamp() => base.GetTimestamp() + Interlocked.Read(ref _ahead);
    }

    private sealed class Dev : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = CancellationTokenSource.CreateLinkedTokenSource(Token);

        public Dev(Action<Dev>? prepare = null, bool builds = true, bool haltBeforeBuild = false, bool hotReload = false, TimeProvider? time = null)
        {
            prepare?.Invoke(this);
            Host.HotReload = hotReload;
            Runner = new DevRunner(
                Host,
                builds && !hotReload ? BuildAsync : null,
                (100, 30),
                haltBeforeBuild,
                time ?? TimeProvider.System,
                hotReload ? new DevHotReload(new WatchOutput("/src"), BuildAsync, () => WatchesFiles = true) : null);
            Running = Runner.RunAsync(_stop.Token);
        }

        public FakeHost Host { get; } = new();

        public DevRunner Runner { get; }

        public Task<string?> Running { get; }

        public DevBuild Build { get; set; } = new(true);

        public bool WatchesFiles { get; private set; }

        public async Task<DevEvent> UntilAsync(string message)
        {
            await UntilAsync(runner => runner.Events.Any(entry => entry.Message.Contains(message, StringComparison.Ordinal)));
            return Runner.Events.First(entry => entry.Message.Contains(message, StringComparison.Ordinal));
        }

        public async Task UntilAsync(Func<DevRunner, bool> condition)
        {
            var met = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Check()
            {
                if (condition(Runner))
                {
                    met.TrySetResult();
                }
            }

            Runner.Changed += Check;
            try
            {
                Check();
                await met.Task.WaitAsync(Limit, Token);
            }
            finally
            {
                Runner.Changed -= Check;
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await Running;
            _stop.Dispose();
        }

        private Task<DevBuild> BuildAsync(CancellationToken cancellationToken)
        {
            Host.Record("build");
            return Task.FromResult(Build);
        }
    }

    private sealed class FakeHost : IDevHost
    {
        private readonly object _sync = new();
        private readonly List<string> _calls = [];
        private SessionInfo? _session;
        private string? _output;

        public List<ErrorResult> Errors { get; } = [];

        public bool FailNextResize { get; set; }

        /// <summary>
        /// Whether the session runs <c>dotnet watch</c>, whose app connects later.
        /// </summary>
        public bool HotReload { get; set; }

        public IReadOnlyList<string> Calls
        {
            get
            {
                lock (_sync)
                {
                    return [.. _calls];
                }
            }
        }

        public void Record(string call)
        {
            lock (_sync)
            {
                _calls.Add(call);
            }
        }

        public void Exit(int code, string output)
        {
            _output = output;
            _session = _session! with { Exited = true, ExitCode = code };
        }

        public void Remove() => _session = null;

        public void Connect(AppLayerInfo app) => _session = _session! with { AppLayer = app };

        public Task LeaveHotReloadAsync(CancellationToken cancellationToken)
        {
            Record("leave");
            HotReload = false;
            _session = null;
            Output = string.Empty;
            return Task.CompletedTask;
        }

        public Task<SessionInfo> StartAsync(int width, int height, CancellationToken cancellationToken)
        {
            Record($"start {width}x{height}");
            return Run(1, width, height);
        }

        public Task<SessionInfo> RestartAsync(CancellationToken cancellationToken)
        {
            Record("restart");
            return Run(_session!.Pid + 1, _session.Width, _session.Height);
        }

        public Task HaltAsync(CancellationToken cancellationToken)
        {
            Record("halt");
            _session = _session! with { Exited = true };
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("The loop never stops the session.");

        public string Output { get; set; } = string.Empty;

        public Task<OutputResult> OutputAsync(long since, CancellationToken cancellationToken)
            => Task.FromResult(new OutputResult(since, Output.Length, Output[(int)since..]));

        public Task ResizeAsync(int width, int height, CancellationToken cancellationToken)
        {
            Record($"resize {width}x{height}");
            if (FailNextResize)
            {
                FailNextResize = false;
                throw new DiagnosticsProtocolException(DiagnosticsErrorCodes.HostUnavailable, "busy");
            }

            _session = _session! with { Width = width, Height = height };
            return Task.CompletedTask;
        }

        public Task<SessionInfo?> FindAsync(CancellationToken cancellationToken) => Task.FromResult(_session);

        public Task<ErrorsResult> ErrorsAsync(long since, CancellationToken cancellationToken)
        {
            if (_session!.Exited)
            {
                throw new DiagnosticsProtocolException(
                    DiagnosticsErrorCodes.ProcessExited,
                    "exited",
                    errorData: JsonSerializer.SerializeToElement(new ProcessExitedData(_session.ExitCode, _output), HostJsonContext.Default.ProcessExitedData));
            }

            var errors = Errors.ToList();
            return Task.FromResult(new ErrorsResult([.. errors.Where(error => error.Seq >= since)], errors.Count));
        }

        public Task<IAppScreen> OpenScreenAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        private Task<SessionInfo> Run(int pid, int width, int height)
        {
            _session = new SessionInfo("myapp", "pty", pid, width, height, "myapp", DateTimeOffset.UnixEpoch.AddSeconds(pid), Exited: false, AppLayer: new AppLayerInfo(Connected: !HotReload), Framework: "net10.0", Configuration: "Debug", Ui: "http://127.0.0.1:1/?t=x#myapp");
            return Task.FromResult(_session);
        }
    }
}
