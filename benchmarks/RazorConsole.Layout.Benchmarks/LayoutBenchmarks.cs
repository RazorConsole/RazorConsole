// Copyright (c) RazorConsole. All rights reserved.

using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Toolchains.InProcess.NoEmit;
using FpsBenchmark.Components;
using Microsoft.Extensions.DependencyInjection;
using RazorConsole.Core.Layout;
using RazorConsole.Core.Rendering;
using RazorConsole.Core.Vdom;
using RazorConsole.Testing;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace RazorConsole.Layout.Benchmarks;

/// <summary>
/// Times the widget layout pipeline on the benchmark scenarios without a terminal or a frame loop.
/// A render batch builds a new widget tree every time, so each benchmark starts from a fresh translation:
/// <see cref="Translate"/> is the tree build, <see cref="TranslateAndLayout"/> adds measure and arrange, and
/// <see cref="TranslateLayoutAndPaint"/> adds paint. Subtract one from the next to get the layout and paint costs.
/// </summary>
[MemoryDiagnoser]
[Config(typeof(InProcessConfig))]
public class LayoutBenchmarks
{
    private const int Width = 120;
    private const int Height = 40;

    private HeadlessTerminal _terminal = null!;
    private WidgetTranslationContext _context = null!;
    private VNode _root = null!;
    private RenderOptions _options = null!;
    private readonly LayoutEngine _engine = new();

    [Params("flat", "tree", "markdown", "list", "table")]
    public string Scenario { get; set; } = "flat";

    [Params("ascii", "cjk")]
    public string Text { get; set; } = "ascii";

    [GlobalSetup]
    public void Setup()
    {
        var options = new HeadlessTerminalOptions
        {
            Width = Width,
            Height = Height,
            Parameters = new Dictionary<string, object?>
            {
                [nameof(BenchmarkScenarios.Mode)] = Scenario,
                [nameof(BenchmarkScenarios.Text)] = Text,
                [nameof(BenchmarkScenarios.Rows)] = Scenario == "table" ? 50 : 3,
                [nameof(BenchmarkScenarios.Panels)] = 20,
                [nameof(BenchmarkScenarios.Items)] = 1000,
            },
        };

        _terminal = HeadlessTerminal.StartAsync<BenchmarkScenarios>(options).GetAwaiter().GetResult();
        _context = _terminal.Services.GetRequiredService<WidgetTranslationContext>();
        _root = _terminal.Services.GetRequiredService<ConsoleRenderer>().RefreshSnapshot().Root
            ?? throw new InvalidOperationException("The scenario rendered no tree.");

        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(TextWriter.Null),
        });
        _options = new RenderOptions(console.Profile.Capabilities, new Size(Width, Height));
    }

    [GlobalCleanup]
    public void Cleanup() => _terminal.DisposeAsync().AsTask().GetAwaiter().GetResult();

    [Benchmark(Baseline = true)]
    public Widget Translate() => _context.Translate(_root);

    [Benchmark]
    public LayoutResult TranslateAndLayout()
        => _engine.Layout(_context.Translate(_root), new BoxConstraints(0, Width, 0, Height));

    [Benchmark]
    public int TranslateLayoutAndPaint()
    {
        var result = _engine.Layout(_context.Translate(_root), new BoxConstraints(0, Width, 0, Height));
        var segments = 0;
        foreach (var unused in result.PaintToRenderable().Render(_options, Width))
        {
            segments++;
        }

        return segments;
    }

    private sealed class InProcessConfig : ManualConfig
    {
        public InProcessConfig()
        {
            // The repository pins SDKs and builds with central package management, which the generated
            // benchmark project of the default toolchain does not share, so the benchmarks run in this process.
            AddJob(Job.ShortRun.WithToolchain(InProcessNoEmitToolchain.Instance));
        }
    }
}
