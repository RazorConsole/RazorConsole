// Copyright (c) RazorConsole. All rights reserved.

using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RazorConsole.Cli.Host;
using RazorConsole.Cli.Operations;
using RazorConsole.Core;
using RazorConsole.Core.Diagnostics.Protocol;

namespace RazorConsole.Cli.Dev;

/// <summary>
/// The <c>dev</c> verb: the dev console in this terminal, and the app in a session of the session host.
/// </summary>
internal static class DevCommand
{
    private const string DefaultConfiguration = "Debug";

    /// <summary>
    /// Runs until the user quits or the session ends.
    /// </summary>
    /// <returns>The result to print once the terminal is the shell's again.</returns>
    public static async Task<CliResult> RunAsync(DevRequest request, CliGlobalOptions options, HostConnector connector, CancellationToken cancellationToken)
    {
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            throw new DiagnosticsProtocolException(DiagnosticsErrorCodes.Usage, "dev needs an interactive terminal. Use 'razorconsole start' in scripts.");
        }

        var name = options.Session ?? request.DefaultSession;
        var configuration = request.Configuration ?? DefaultConfiguration;
        var isProject = request.TargetKind == StartTargetKind.Project;
        var framework = isProject
            ? await ProjectFramework.ResolveAsync(request.TargetPath, request.Framework, configuration, cancellationToken).ConfigureAwait(false)
            : null;

        // An optimized build cannot be updated while it runs.
        var hotReload = isProject && !request.NoWatch && !string.Equals(configuration, "Release", StringComparison.OrdinalIgnoreCase);
        var host = new DevHost(connector, new StartParams(
            name,
            request.TargetKind,
            request.TargetPath,
            request.Arguments,
            Width: 0,
            Height: 0,
            request.Environment,
            request.WorkingDirectory,
            StartRequest.DefaultTerminalType,
            NoWait: true,
            (long)options.Timeout.TotalMilliseconds,
            framework,
            isProject ? configuration : null,
            request.NoUi,
            NoBuild: true,
            HotReload: hotReload));

        // Before a build that may take a while.
        if (await host.FindAsync(cancellationToken).ConfigureAwait(false) is not null)
        {
            throw new DiagnosticsProtocolException(
                DiagnosticsErrorCodes.InvalidParams,
                $"A session named '{name}' already exists. Stop it with 'razorconsole stop {name}', or pick another name with -s.");
        }

        var size = (Width: request.Width ?? Math.Max(1, Console.WindowWidth), Height: request.Height ?? Math.Max(1, Console.WindowHeight));
        DevWatcher? watcher = null;
        DevRunner? runner = null;
        Task<DevBuild> BuildAsync(CancellationToken token) => DevBuild.RunAsync(request.TargetPath, framework!, configuration, token);
        runner = new DevRunner(
            host,
            isProject && !hotReload ? BuildAsync : null,
            size,
            haltBeforeBuild: OperatingSystem.IsWindows(),
            TimeProvider.System,
            hotReload
                ? new DevHotReload(
                    new WatchOutput(ProjectFramework.ProjectDirectory(request.TargetPath)),
                    BuildAsync,
                    () => watcher = DevWatcher.ForProject(request.TargetPath, runner!.Update, TimeProvider.System))
                : null);

        // dotnet watch looks after a project's files itself.
        if (!request.NoWatch && !hotReload)
        {
            watcher = isProject
                ? DevWatcher.ForProject(request.TargetPath, runner.Update, TimeProvider.System)
                : DevWatcher.ForFile(request.TargetPath, runner.Update, TimeProvider.System);
        }

        // Closing the terminal window must not leave the app running in the session host.
        using var hangUp = PosixSignalRegistration.Create(PosixSignal.SIGHUP, context =>
        {
            context.Cancel = true;
            runner.Quit();
        });

        var followsSize = request.Width is null && request.Height is null;
        var showApp = false;
        var leaveConsole = new TaskCompletionSource();
        var console = new DevConsoleOptions(
            request.DisplayName,
            name,
            followsSize,
            url => OpenBrowser(url, runner),
            () =>
            {
                showApp = true;
                leaveConsole.TrySetResult();
            },
            request.EscapeKey);
        if (request.Open)
        {
            OpenWhenKnown(runner, console);
        }

        string? ended = null;
        try
        {
            var running = runner.RunAsync(cancellationToken);
            while (!running.IsCompleted)
            {
                showApp = false;
                leaveConsole = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                await ShowConsoleAsync(runner, console, Task.WhenAny(running, leaveConsole.Task), cancellationToken).ConfigureAwait(false);
                if (showApp && !running.IsCompleted)
                {
                    await ShowAppAsync(runner, host, request.EscapeKey, running, cancellationToken).ConfigureAwait(false);
                    if (!followsSize)
                    {
                        runner.Resize(size.Width, size.Height);
                    }
                }
            }

            ended = await running.ConfigureAwait(false);
        }
        finally
        {
            watcher?.Dispose();

            // Also after Ctrl+C, which cancelled the token, and after a failure of the dev console.
            if (ended is null && runner.Session is not null && !request.Keep)
            {
                await host.StopAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }

        var text = ended
            ?? (runner.Session is null ? null
                : request.Keep ? $"{name} keeps running. Stop it with 'razorconsole stop {name}'."
                : $"stopped {name}");
        return CliResult.Success(name, null, text);
    }

    // Shows the dev console until the user asks for the app or the runner ends.
    private static async Task ShowConsoleAsync(DevRunner runner, DevConsoleOptions console, Task until, CancellationToken cancellationToken)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.UseRazorConsole<DevConsole>();
        builder.Services.AddSingleton(runner);
        builder.Services.AddSingleton(console);
        builder.Services.Configure<ConsoleAppOptions>(options =>
        {
            options.EnableTerminalResizing = true;
            options.ConsoleLiveDisplayOptions.EnableMouseEvents = true;
            options.ConsoleLiveDisplayOptions.EnableSynchronizedUpdates = true;

            // The dev console is a tool: it must not show up as an app in the dev UI or in 'attach'.
            options.Diagnostics = RazorConsoleDiagnostics.Disabled;
        });

        using var app = builder.Build();
        await app.StartAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Ctrl+C ends the app host first.
            using (app.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.Register(runner.Quit))
            {
                await until.ConfigureAwait(false);
            }
        }
        finally
        {
            await app.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    // Hands the terminal to the app until the escape key, or until the app no longer runs: then the log says why.
    private static async Task ShowAppAsync(DevRunner runner, DevHost host, EscapeKey escape, Task running, CancellationToken cancellationToken)
    {
        using var leave = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        void OnChanged()
        {
            if (runner.State == DevState.NotRunning)
            {
                leave.Cancel();
            }
        }

        runner.Changed += OnChanged;
        try
        {
            OnChanged();
            var screen = await host.OpenScreenAsync(leave.Token).ConfigureAwait(false);
            await using (screen.ConfigureAwait(false))
            {
                using var terminal = new RawConsole();
                var showing = PassThrough.RunAsync(terminal, screen, escape, runner.Resize, leave.Token);
                await Task.WhenAny(showing, running).ConfigureAwait(false);
                await leave.CancelAsync().ConfigureAwait(false);
                await showing.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (leave.IsCancellationRequested)
        {
        }
        catch (DiagnosticsProtocolException ex)
        {
            runner.Log("app", DevEventLevel.Error, "could not be shown", ex.Message);
        }
        finally
        {
            runner.Changed -= OnChanged;
        }
    }

    private static void OpenWhenKnown(DevRunner runner, DevConsoleOptions console)
    {
        void OnChanged()
        {
            if (runner.Session?.Ui is { } url)
            {
                runner.Changed -= OnChanged;
                console.OpenUi(url);
            }
        }

        runner.Changed += OnChanged;
    }

    private static void OpenBrowser(string url, DevRunner runner)
    {
        // The openers of Linux and macOS may write to the terminal, which belongs to the dev console.
        var startInfo = OperatingSystem.IsWindows()
            ? new ProcessStartInfo(url) { UseShellExecute = true }
            : new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open", [url]) { RedirectStandardOutput = true, RedirectStandardError = true };
        try
        {
            using var process = Process.Start(startInfo);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            runner.Log("dev UI", DevEventLevel.Error, "no browser could be opened; open the address yourself");
        }
    }
}
