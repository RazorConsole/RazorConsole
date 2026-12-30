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
            NoBuild: true));

        // Before a build that may take a while.
        if (await host.FindAsync(cancellationToken).ConfigureAwait(false) is not null)
        {
            throw new DiagnosticsProtocolException(
                DiagnosticsErrorCodes.InvalidParams,
                $"A session named '{name}' already exists. Stop it with 'razorconsole stop {name}', or pick another name with -s.");
        }

        var runner = new DevRunner(
            host,
            isProject ? token => DevBuild.RunAsync(request.TargetPath, framework, configuration, token) : null,
            (request.Width ?? Math.Max(1, Console.WindowWidth), request.Height ?? Math.Max(1, Console.WindowHeight)),
            haltBeforeBuild: OperatingSystem.IsWindows(),
            TimeProvider.System);

        using var watcher = request.NoWatch ? null
            : isProject ? DevWatcher.ForProject(request.TargetPath, runner.Update, TimeProvider.System)
            : DevWatcher.ForFile(request.TargetPath, runner.Update, TimeProvider.System);

        // Closing the terminal window must not leave the app running in the session host.
        using var hangUp = PosixSignalRegistration.Create(PosixSignal.SIGHUP, context =>
        {
            context.Cancel = true;
            runner.Quit();
        });

        var console = new DevConsoleOptions(request.DisplayName, name, FollowsSize: request.Width is null && request.Height is null, url => OpenBrowser(url, runner));
        string? ended = null;
        try
        {
            ended = await ShowAsync(runner, console, request.Open, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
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

    private static async Task<string?> ShowAsync(DevRunner runner, DevConsoleOptions console, bool open, CancellationToken cancellationToken)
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
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, app.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping);
        if (open)
        {
            OpenWhenKnown(runner, console);
        }

        try
        {
            return await runner.RunAsync(stopping.Token).ConfigureAwait(false);
        }
        finally
        {
            await app.StopAsync(CancellationToken.None).ConfigureAwait(false);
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
