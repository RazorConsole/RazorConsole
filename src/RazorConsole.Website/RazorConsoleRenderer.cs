// Copyright (c) RazorConsole. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RazorConsole.Core;
using RazorConsole.Core.Diagnostics;
using RazorConsole.Core.Diagnostics.Imaging;
using RazorConsole.Core.Diagnostics.Protocol;
using RazorConsole.Core.Focus;
using RazorConsole.Core.Input;
using RazorConsole.Core.Rendering;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace RazorConsole.Website;

internal interface IRazorConsoleRenderer : IAsyncDisposable
{
    Task HandleTerminalInputAsync(string data);
    void HandleResize(int cols, int rows);
    Task<string> QueryDiagnosticsAsync(string method, string? parameters);
    Task<string> ScreenshotAsync();
    event Action<string>? SnapshotRendered;
}

internal class RazorConsoleRenderer<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TComponent> : IRazorConsoleRenderer
    where TComponent : IComponent
{
    private readonly string _componentId;
    private readonly int _initialCols;
    private readonly int _initialRows;
    private IServiceProvider? _serviceProvider;
    private ConsoleRenderer? _consoleRenderer;
    private XTermTerminal? _terminal;
    private InputRouter? _input;
    private Task _inputLoop = Task.CompletedTask;
    private readonly CancellationTokenSource _shutdown = new();

    // One decoder for the terminal's input stream: an escape sequence split across onData chunks is still decoded.
    private readonly TerminalInputDecoder _decoder = new();
    private TerminalMonitor? _terminalMonitor;
    private ConsoleLiveDisplayContext? _liveContext;
    private IDisposable? _focusSubscription;
    private bool _disposed;
    private readonly SemaphoreSlim _inputGate = new(1, 1);
    private FramePresenter? _canvas;
    private Task? _initializationTask;

    // The workbench reads the app through these. The browser never opens a diagnostics endpoint, so the parts it
    // would use are put together here instead.
    private readonly DiagnosticsState _diagnostics = new();
    private DiagnosticsSnapshotObserver? _diagnosticsObserver;
    private DiagnosticsQueryHandler? _queries;
    public event Action<string>? SnapshotRendered;

    public RazorConsoleRenderer(string componentId, int cols, int rows)
    {
        _componentId = componentId;
        _initialCols = cols > 0 ? cols : 80;
        _initialRows = rows > 0 ? rows : 150;
        _initializationTask = InitializeAsync();
    }

    private Task EnsureInitializedAsync()
    {
        if (_initializationTask is null)
        {
            _initializationTask = InitializeAsync();
        }
        return _initializationTask;
    }

    /// <summary>
    /// Initializes the rendering pipeline so components can be materialized outside the console host.
    /// </summary>
    private async Task InitializeAsync()
    {
        if (_serviceProvider is not null)
        {
            throw new InvalidOperationException("The renderer has already been initialized.");
        }

        var services = new ServiceCollection();
        services.Configure<ConsoleAppOptions>(options =>
        {
            options.ConsoleLiveDisplayOptions.EnableMouseEvents = true;
        });
        services.AddSingleton<ILoggerFactory>(_ => new LoggerFactory(
            [new DiagnosticsLoggerProvider(_diagnostics)],
            new LoggerFilterOptions { MinLevel = DiagnosticsLoggerProvider.MinimumLevel }));
        services.AddRazorConsoleServices();
        services.AddSingleton(new TerminalMonitor(_initialCols, _initialRows));

        _serviceProvider = services.BuildServiceProvider();
        _consoleRenderer = _serviceProvider.GetRequiredService<ConsoleRenderer>();
        _input = _serviceProvider.GetRequiredService<InputRouter>();
        var focusManager = _serviceProvider.GetRequiredService<FocusManager>();
        var options = _serviceProvider.GetRequiredService<IOptions<ConsoleAppOptions>>().Value;

        var terminalMonitor = _serviceProvider.GetRequiredService<TerminalMonitor>();
        _terminalMonitor = terminalMonitor;
        _diagnostics.FocusedKey = () => focusManager.CurrentFocusKey;
        _input.Observer = _diagnostics;
        _diagnosticsObserver = new DiagnosticsSnapshotObserver(_diagnostics, _consoleRenderer, terminalMonitor);
        _diagnosticsObserver.Start();
        _queries = new DiagnosticsQueryHandler(
            _diagnostics,
            new DiagnosticsAppQueries(_diagnostics, focusManager, _serviceProvider.GetRequiredService<NavigationManager>()),
            _diagnosticsObserver,
            _serviceProvider.GetRequiredService<ILoggerFactory>().CreateLogger<DiagnosticsQueryHandler>());

        await _consoleRenderer.MountComponentAsync<TComponent>(ParameterView.Empty, default).ConfigureAwait(false);

        // Every presented frame is written to the component's xterm.js terminal as ANSI.
        _terminal = new XTermTerminal(
            options.ConsoleLiveDisplayOptions,
            _componentId,
            _initialCols,
            _initialRows,
            text => SnapshotRendered?.Invoke(text),
            () => _disposed);
        // The app is laid out for the terminal's size, and again after the page resizes it.
        terminalMonitor.Follow(_terminal, trackResizes: true);
        _canvas = new FramePresenter(
            _terminal,
            _serviceProvider.GetService<ILoggerFactory>()?.CreateLogger<FramePresenter>(),
            [new DiagnosticsFrameObserver(_diagnostics)]);

        // Pass null for initialView to the context. This forces the context to treat the
        // canvas as empty/dirty and perform an initial render of the snapshot.
        var consoleLiveDisplayContext = new ConsoleLiveDisplayContext(_canvas, _consoleRenderer, terminalMonitor);
        _liveContext = consoleLiveDisplayContext;

        // The focus follows every render from here on, starting with the latest one; input starts once its focus events ran.
        _focusSubscription = await _consoleRenderer.TrackAsync(focusManager).ConfigureAwait(false);
        await focusManager.WhenRenderFocusChangesDeliveredAsync().ConfigureAwait(false);
        _inputLoop = _input.RunAsync(input: null, _shutdown.Token);
    }

    /// <summary>
    /// Render Razor component to ANSI string that can be sent to xterm.js.
    /// </summary>
    /// <returns></returns>
    public async Task<string> RenderAsync()
    {
        await EnsureInitializedAsync().ConfigureAwait(false);

        if (_consoleRenderer is null)
        {
            throw new InvalidOperationException("The renderer has not been initialized.");
        }
        var sw = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.Yes,
            ColorSystem = ColorSystemSupport.Standard,
            Out = new AnsiConsoleOutput(sw)
        });

        console.Profile.Width = _initialCols;
        console.Profile.Height = _initialRows;

        var consoleOption = new RenderOptions(console.Profile.Capabilities, new Size(_initialCols, _initialRows));

        var snapshot = await _consoleRenderer.MountComponentAsync<TComponent>(ParameterView.Empty, CancellationToken.None);

        try
        {
            console.Write(snapshot.Source!.Paint().ToRenderable());
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error rendering component: {ex.Message} {ex.StackTrace}");

            throw;
        }

        return sw.ToString();
    }

    public async Task HandleTerminalInputAsync(string data)
    {
        await EnsureInitializedAsync().ConfigureAwait(false);
        await _inputGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_disposed && _input is not null)
            {
                // xterm.js sends an empty string after an idle interval, which resolves a standalone Escape.
                var events = TerminalInputEvents.Decode(_decoder, data, endOfInput: false);
                if (events.Count > 0)
                {
                    await _input.Submit(events, InputSource.Browser).Completion.ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _inputGate.Release();
        }
    }

    /// <summary>
    /// Answers one method of the diagnostics protocol, as the endpoint of a console app does.
    /// </summary>
    /// <param name="method">The method, such as <c>tree</c>.</param>
    /// <param name="parameters">Its parameters as JSON.</param>
    /// <returns>The response message as JSON, with a <c>result</c> or an <c>error</c>.</returns>
    public async Task<string> QueryDiagnosticsAsync(string method, string? parameters)
    {
        await EnsureInitializedAsync().ConfigureAwait(false);
        using var document = parameters is null ? null : JsonDocument.Parse(parameters);
        var request = new DiagnosticsMessage { Id = 1, Method = method, Params = document?.RootElement };
        var response = await _queries!.HandleAsync(request, 1).ConfigureAwait(false);
        return JsonSerializer.Serialize(response, DiagnosticsJsonContext.Default.DiagnosticsMessage);
    }

    /// <summary>Draws the screen as an SVG image, as <c>razorconsole screen --format svg</c> does.</summary>
    public async Task<string> ScreenshotAsync()
    {
        await EnsureInitializedAsync().ConfigureAwait(false);
        await _queries!.GetCurrentFrameAsync().ConfigureAwait(false);
        var screen = _queries.Queries.Screen(new ScreenParams(IncludeCells: true));
        return SvgFrameWriter.Write(FrameSceneBuilder.Build(screen.Cells!));
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        await EnsureInitializedAsync().ConfigureAwait(false);
        await _inputGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await _shutdown.CancelAsync().ConfigureAwait(false);
            await _inputLoop.ConfigureAwait(false);
            _focusSubscription?.Dispose();
            _diagnosticsObserver?.Dispose();
            // Async: on the single-threaded browser runtime, a blocking dispose would wait on the frame loop forever.
            if (_liveContext is not null)
            {
                await _liveContext.DisposeAsync().ConfigureAwait(false);
            }

            _terminalMonitor?.Dispose();
            if (_serviceProvider is IAsyncDisposable services)
            {
                await services.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _inputGate.Release();
        }
    }

    /// <summary>
    /// Handles terminal resize events from the browser by updating console dimensions and triggering a re-render.
    /// </summary>
    public void HandleResize(int cols, int rows)
    {
        if (_disposed || _terminal is null || _canvas is null || cols < 1 || rows < 1)
        {
            return;
        }

        // The terminal lays its ANSI out for the new size and reports it; the monitor follows and lays the app out again.
        _terminal.Resize(cols, rows);

        // Trigger a refresh to re-render with the new dimensions
        _canvas.Refresh();
    }
}
