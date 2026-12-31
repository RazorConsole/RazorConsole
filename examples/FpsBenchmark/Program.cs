// Copyright (c) RazorConsole. All rights reserved.

using System.Diagnostics;
using System.Text.Json;
using FpsBenchmark;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RazorConsole.Core;
using RazorConsole.Testing;
using Spectre.Console;

// Usage: dotnet run -c Release --project examples/FpsBenchmark -- [--mode flat|tree|markdown|list|table|input] [--rows N] [--panels N] [--items N]
//        [--text ascii|cjk|emoji] [--churn] [--size WxH] [--seconds N [--runs N] [--out file] [--format text|json|csv]]
//        input mode: [--keys N] [--panels N] [--runs N] [--out file] [--format text|json|csv] (no --seconds)
var rows = IntArg("--rows", 20);
var panels = IntArg("--panels", StringArg("--mode") == "input" ? 5 : 20);
var keys = IntArg("--keys", 200);
var items = IntArg("--items", 1000);
var dirty = IntArg("--dirty", int.MaxValue);
var seconds = IntArg("--seconds", 0);
var runs = Math.Max(1, IntArg("--runs", 1));
var churn = args.Contains("--churn");
var mode = (StringArg("--mode") ?? "flat").ToLowerInvariant();
var text = (StringArg("--text") ?? "ascii").ToLowerInvariant();
var format = (StringArg("--format") ?? "text").ToLowerInvariant();
var sizeArg = StringArg("--size");

if (mode is not ("flat" or "tree" or "markdown" or "list" or "table" or "input"))
{
    return Fail($"Unknown --mode '{mode}'. Use flat, tree, markdown, list, table or input.");
}

if (text is not ("ascii" or "cjk" or "emoji"))
{
    return Fail($"Unknown --text '{text}'. Use ascii, cjk or emoji.");
}

if (format is not ("text" or "json" or "csv"))
{
    return Fail($"Unknown --format '{format}'. Use text, json or csv.");
}

int? width = null;
int? height = null;
if (sizeArg is not null)
{
    var parts = sizeArg.Split('x', 'X');
    if (parts.Length != 2 || !int.TryParse(parts[0], out var w) || !int.TryParse(parts[1], out var h) || w < 1 || h < 1)
    {
        return Fail($"Invalid --size '{sizeArg}'. Use WIDTHxHEIGHT, for example 120x40.");
    }

    width = w;
    height = h;
}

if (runs > 1)
{
    if (seconds <= 0 && mode != "input")
    {
        return Fail("--runs needs --seconds, because each run is a headless run of that length.");
    }

    return RunRepeatedly();
}

if (mode == "input")
{
    var inputResult = Format(await RunInputAsync());
    if (StringArg("--out") is { } inputOut)
    {
        File.WriteAllText(inputOut, inputResult);
    }
    else
    {
        Console.WriteLine(inputResult);
    }

    return 0;
}

if (width is { } fixedWidth && height is { } fixedHeight)
{
    // The live display and the layout read the size from the console profile, so fixing it makes runs comparable.
    AnsiConsole.Console.Profile.Width = fixedWidth;
    AnsiConsole.Console.Profile.Height = fixedHeight;
}

var counter = new FrameCounter { Rows = rows, Panels = panels, Dirty = dirty, Items = items, Text = text, Churn = churn, Mode = mode };

AnsiConsole.Console = new CountingConsole(AnsiConsole.Console, counter);

var builder = Host.CreateDefaultBuilder(args)
    .UseRazorConsole<FpsBenchmark.Components.App>(configure: hostBuilder =>
    {
        hostBuilder.ConfigureServices(services =>
        {
            services.AddSingleton(counter);
        });
    });

if (seconds > 0)
{
    // Headless run for before/after numbers. A dedicated thread keeps the timer independent of the
    // thread pool, which the animation loop keeps busy, and a file avoids the live display's console.
    var outPath = StringArg("--out") ?? "fps-summary.txt";
    new Thread(() =>
    {
        Thread.Sleep(TimeSpan.FromSeconds(seconds));
        File.WriteAllText(outPath, Format(CreateResult()));
        Environment.Exit(0);
    })
    { IsBackground = true }.Start();
}

await builder.Build().RunAsync();
Console.WriteLine(Format(CreateResult()));
return 0;

// Types keys into a text box on a page of static panels and times each one until the frame that shows it. This
// runs in a headless terminal, so it measures the render pipeline and not a real console.
async Task<BenchmarkResult> RunInputAsync()
{
    var options = new HeadlessTerminalOptions
    {
        Width = width ?? 120,
        Height = height ?? 40,
        Parameters = new Dictionary<string, object?> { ["Panels"] = panels },
    };

    await using var terminal = await HeadlessTerminal.StartAsync<FpsBenchmark.Components.InputApp>(options);
    var typed = 0;

    async Task<double> TypeKeyAsync()
    {
        var offset = typed % 26;
        typed++;
        var start = Stopwatch.GetTimestamp();
        await terminal.SendKeyAsync(new ConsoleKeyInfo((char)('a' + offset), ConsoleKey.A + offset, shift: false, alt: false, control: false));
        await terminal.WaitUntilAsync(frame => frame.ContainsText($"Length: {typed}"), TimeSpan.FromSeconds(10));
        return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    for (var i = 0; i < 20; i++)
    {
        await TypeKeyAsync();
    }

    var allocatedBefore = GC.GetTotalAllocatedBytes(precise: false);
    var gen0 = GC.CollectionCount(0);
    var gen1 = GC.CollectionCount(1);
    var gen2 = GC.CollectionCount(2);
    var latencies = new double[keys];
    for (var i = 0; i < keys; i++)
    {
        latencies[i] = await TypeKeyAsync();
    }

    var allocated = GC.GetTotalAllocatedBytes(precise: false) - allocatedBefore;
    Array.Sort(latencies);
    return new BenchmarkResult
    {
        Mode = "input",
        Panels = panels,
        Size = $"{options.Width}x{options.Height}",
        Keys = keys,
        Frames = keys,
        InputMsP50 = latencies[Math.Clamp((int)Math.Ceiling(0.50 * keys) - 1, 0, keys - 1)],
        InputMsP95 = latencies[Math.Clamp((int)Math.Ceiling(0.95 * keys) - 1, 0, keys - 1)],
        InputMsMax = latencies[^1],
        AllocatedBytesPerFrame = (double)allocated / keys,
        Gen0Collections = GC.CollectionCount(0) - gen0,
        Gen1Collections = GC.CollectionCount(1) - gen1,
        Gen2Collections = GC.CollectionCount(2) - gen2,
    };
}

BenchmarkResult CreateResult()
{
    var elapsedSeconds = Stopwatch.GetElapsedTime(counter.StartTimestamp).TotalSeconds;
    var stats = counter.GetStats();
    var drawnFps = counter.Writes / elapsedSeconds;
    return new BenchmarkResult
    {
        Mode = mode,
        Text = text,
        Churn = churn,
        Rows = rows,
        Panels = panels,
        Items = items,
        Size = width is { } w && height is { } h ? $"{w}x{h}" : "auto",
        Seconds = elapsedSeconds,
        Frames = counter.Frames,
        Writes = counter.Writes,
        RenderFps = counter.Frames / elapsedSeconds,
        DrawnFps = drawnFps,
        DrawnFpsMin = drawnFps,
        DrawnFpsMax = drawnFps,
        FrameMsP50 = stats.FrameMsP50,
        FrameMsP95 = stats.FrameMsP95,
        AllocatedBytesPerFrame = stats.AllocatedBytesPerFrame,
        Gen0Collections = stats.Gen0Collections,
        Gen1Collections = stats.Gen1Collections,
        Gen2Collections = stats.Gen2Collections,
    };
}

string Format(BenchmarkResult result) => format switch
{
    "json" => result.ToJson(),
    "csv" => result.ToCsv(),
    _ => result.ToText(),
};

// Each run is a fresh process (a warm-up-free, isolated run), so the parent only starts them and combines the results.
int RunRepeatedly()
{
    var results = new List<BenchmarkResult>();
    var processPath = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot find the benchmark executable.");
    var hostedByDotnet = string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase);

    for (var run = 1; run <= runs; run++)
    {
        var resultPath = Path.Combine(Path.GetTempPath(), $"fps-benchmark-{Environment.ProcessId}-{run}.json");
        var startInfo = new ProcessStartInfo(processPath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };

        if (hostedByDotnet)
        {
            startInfo.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
        }

        foreach (var arg in ChildArguments(resultPath))
        {
            startInfo.ArgumentList.Add(arg);
        }

        using var child = Process.Start(startInfo) ?? throw new InvalidOperationException("Cannot start the benchmark run.");
        child.StandardInput.Close();
        child.OutputDataReceived += (_, _) => { };
        child.ErrorDataReceived += (_, _) => { };
        child.BeginOutputReadLine();
        child.BeginErrorReadLine();
        if (!child.WaitForExit(TimeSpan.FromSeconds(seconds + 60)))
        {
            child.Kill(entireProcessTree: true);
            return Fail($"Run {run} did not finish.");
        }

        if (!File.Exists(resultPath))
        {
            return Fail($"Run {run} produced no result (exit code {child.ExitCode}).");
        }

        results.Add(JsonSerializer.Deserialize<BenchmarkResult>(File.ReadAllText(resultPath), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!);
        File.Delete(resultPath);
        Console.Error.WriteLine(mode == "input"
            ? $"run {run}/{runs}: inputMs p50={results[^1].InputMsP50:F2}"
            : $"run {run}/{runs}: drawnFps={results[^1].DrawnFps:F1}");
    }

    var combined = Format(BenchmarkResult.Combine(results));
    if (StringArg("--out") is { } path)
    {
        File.WriteAllText(path, combined);
    }
    else
    {
        Console.WriteLine(combined);
    }

    return 0;
}

// The arguments of one run: the same options, but a single headless run that writes JSON to a temporary file.
IEnumerable<string> ChildArguments(string resultPath)
{
    var skip = new HashSet<string> { "--runs", "--out", "--format" };
    for (var i = 0; i < args.Length; i++)
    {
        if (skip.Contains(args[i]))
        {
            i++;
            continue;
        }

        yield return args[i];
    }

    yield return "--format";
    yield return "json";
    yield return "--out";
    yield return resultPath;
}

int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 2;
}

int IntArg(string name, int fallback)
{
    var value = StringArg(name);
    return value is not null && int.TryParse(value, out var parsed) ? parsed : fallback;
}

string? StringArg(string name)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}
