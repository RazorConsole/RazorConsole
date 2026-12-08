// Copyright (c) RazorConsole. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RazorConsole.Core.Controllers;
using RazorConsole.Core.Diagnostics;
using RazorConsole.Core.Focus;
using RazorConsole.Core.Input;
using RazorConsole.Core.Rendering;
using RazorConsole.Core.Utilities;
using Spectre.Console;

namespace RazorConsole.Core;

/// <summary>
/// Extension methods for wiring Razor Console into generic host builders.
/// </summary>
public static class HostBuilderExtension
{
    /// <summary>
    /// Adds Razor Console services to the specified <see cref="IHostBuilder"/> using the provided root component.
    /// </summary>
    /// <typeparam name="TComponent">The Razor component that acts as the application's root component.</typeparam>
    /// <param name="hostBuilder">The host builder to configure.</param>
    /// <param name="configure">An optional callback to perform additional configuration.</param>
    /// <returns>The configured <see cref="IHostBuilder"/> instance.</returns>
    public static IHostBuilder UseRazorConsole
        <[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TComponent>
    (
        this IHostBuilder hostBuilder,
        Action<IHostBuilder>? configure = null
    )
        where TComponent : IComponent
    {
        RuntimeEncoding.EnsureUtf8();
        hostBuilder.ConfigureServices((context, services) => RegisterDefaults<TComponent>(services, context.HostingEnvironment));
        configure?.Invoke(hostBuilder);

        return hostBuilder;
    }

    /// <summary>
    /// Adds Razor Console services to the specified <see cref="IHostApplicationBuilder"/> using the provided root component.
    /// </summary>
    /// <typeparam name="TComponent">The Razor component that acts as the application's root component.</typeparam>
    /// <param name="hostBuilder">The host application builder to configure.</param>
    /// <param name="configure">An optional callback to perform additional configuration.</param>
    /// <returns>The configured <see cref="IHostApplicationBuilder"/> instance.</returns>
    public static IHostApplicationBuilder UseRazorConsole
    <[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TComponent>
    (
        this IHostApplicationBuilder hostBuilder,
        Action<IHostApplicationBuilder>? configure = null
    )
        where TComponent : IComponent
    {
        RuntimeEncoding.EnsureUtf8();
        RegisterDefaults<TComponent>(hostBuilder.Services, hostBuilder.Environment);

        configure?.Invoke(hostBuilder);

        return hostBuilder;
    }

    private static void RegisterDefaults<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)]
    TComponent>(IServiceCollection services, IHostEnvironment environment) where TComponent : IComponent
    {
        services.AddRazorConsoleServices();
        services.AddHostedService<ComponentService<TComponent>>();

        // The console backend. An app replaces it by registering its own ITerminal after UseRazorConsole; components
        // get the actions of whichever terminal is registered.
        services.TryAddSingleton<ITerminal>(sp =>
        {
            var options = sp.GetRequiredService<ConsoleAppOptions>();
            return new AnsiTerminal(
                options.ConsoleLiveDisplayOptions,
                AnsiConsole.Console,
                sp.GetRequiredService<ConsoleTerminalInput>(),
                new TerminalActions(),
                watchResizes: true);
        });
        services.AddSingleton<ITerminalActions>(sp => sp.GetRequiredService<ITerminal>().Actions);

        // clear all log providers because it would interfere with console rendering
        services.AddLogging(loggingBuilder =>
        {
            loggingBuilder.ClearProviders();
        });

        // After ClearProviders, so the diagnostics log provider survives it.
        services.AddRazorConsoleDiagnostics(environment);
    }
}

internal class ComponentService<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TComponent>(
    ConsoleAppOptions options,
    ConsoleRenderer consoleRenderer,
    FocusManager focusManager,
    InputRouter inputRouter,
    ITerminal terminal,
    TerminalMonitor terminalMonitor,
    ILoggerFactory loggerFactory,
    IEnumerable<ITerminalFrameObserver>? frameObservers = null) : BackgroundService where TComponent : IComponent
{
    private readonly SemaphoreSlim _renderSemaphore = new(1, 1);

    /// <summary>
    /// Ensures exceptions that occur during component execution are surfaced when the host stops.
    /// </summary>
    /// <param name="cancellationToken">A token that requests the stop operation to cancel.</param>
    /// <returns>A task that completes when background processing has stopped.</returns>
    public override Task StopAsync(CancellationToken cancellationToken)
    {
        // Bubble exceptions up into Host.StopAsync, invoked when Host self-stops when a BackgroundService throws
        if (ExecuteTask?.Exception is not null)
        {
            var flattened = ExecuteTask.Exception.Flatten();
            if (flattened.InnerException is not null)
            {
                throw flattened.InnerException;
            }
            else
            {
                throw flattened;
            }
        }

        return base.StopAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        // The app is laid out for the terminal's size, and again after each resize when resizing is enabled.
        terminalMonitor.Follow(terminal, options.EnableTerminalResizing);
        var initialView = await RenderComponentInternalAsync(token).ConfigureAwait(false);

        if (options.AutoClearConsole)
        {
            AnsiConsole.Clear();
        }

        // Disposed last: it waits for the frame being presented before the terminal leaves the alternate screen
        // buffer and turns mouse mode off, so a late frame cannot land on the main screen.
        await using var liveContext = new ConsoleLiveDisplayContext(
            new FramePresenter(
                terminal,
                loggerFactory.CreateLogger<FramePresenter>(),
                frameObservers),
            consoleRenderer,
            terminalMonitor,
            null);
        using var focusSession = focusManager.BeginSession(liveContext, initialView, token);

        // From here on the focus targets follow every render, starting with the latest one, which can be newer than the initial view.
        using var focusTracking = await consoleRenderer.TrackAsync(focusManager).ConfigureAwait(false);
        await focusSession.InitializationTask.ConfigureAwait(false);
        var inputTask = inputRouter.RunAsync(terminal.Input, token);

        await Task.Delay(Timeout.InfiniteTimeSpan, token).ConfigureAwait(false);
    }

    private async Task<ConsoleViewResult> RenderComponentInternalAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await _renderSemaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var parameterView = CreateParameterView();
            var snapshot = await consoleRenderer.MountComponentAsync<TComponent>(parameterView, cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            return ConsoleViewResult.FromSnapshot(snapshot);
        }
        finally
        {
            _renderSemaphore.Release();
        }
    }

    private static ParameterView CreateParameterView() => ParameterView.Empty;
}
