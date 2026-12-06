// Copyright (c) RazorConsole. All rights reserved.

using System.Diagnostics;
using FpsBenchmark;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RazorConsole.Core;
using Spectre.Console;

// Usage: dotnet run -c Release --project examples/FpsBenchmark -- [--mode flat|tree|markdown|list|table] [--rows N] [--panels N] [--items N]
//        [--text ascii|cjk|emoji] [--churn] [--seconds N --out file]
var rows = IntArg("--rows", 20);
var panels = IntArg("--panels", 20);
var seconds = IntArg("--seconds", 0);
var mode = (StringArg("--mode") ?? "flat").ToLowerInvariant();
if (mode is not ("flat" or "tree" or "markdown" or "list" or "table"))
{
    Console.Error.WriteLine($"Unknown --mode '{mode}'. Use flat, tree, markdown, list or table.");
    return 2;
}

var text = (StringArg("--text") ?? "ascii").ToLowerInvariant();
if (text is not ("ascii" or "cjk" or "emoji"))
{
    Console.Error.WriteLine($"Unknown --text '{text}'. Use ascii, cjk or emoji.");
    return 2;
}

var items = IntArg("--items", 1000);
var churn = args.Contains("--churn");

var counter = new FrameCounter { Rows = rows, Panels = panels, Items = items, Text = text, Churn = churn, Mode = mode };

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
        File.WriteAllText(outPath, Summary());
        Environment.Exit(0);
    })
    { IsBackground = true }.Start();
}

await builder.Build().RunAsync();
Console.WriteLine(Summary());
return 0;

string Summary()
{
    var elapsedSeconds = Stopwatch.GetElapsedTime(counter.StartTimestamp).TotalSeconds;
    var detail = mode switch
    {
        "tree" => $"tree panels={panels}",
        "list" => $"list items={items}",
        _ => mode,
    };
    return $"mode={detail} text={text} churn={churn} rows={rows} seconds={elapsedSeconds:F1} " +
        $"renderFps={counter.Frames / elapsedSeconds:F1} drawnFps={counter.Writes / elapsedSeconds:F1} " +
        $"frames={counter.Frames} writes={counter.Writes}";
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
