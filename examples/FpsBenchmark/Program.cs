// Copyright (c) RazorConsole. All rights reserved.

using System.Diagnostics;
using FpsBenchmark;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RazorConsole.Core;
using Spectre.Console;

// Usage: dotnet run -c Release --project examples/FpsBenchmark -- [--mode flat|tree] [--rows N] [--panels N] [--seconds N --out file]
var rows = IntArg("--rows", 20);
var panels = IntArg("--panels", 20);
var seconds = IntArg("--seconds", 0);
var tree = string.Equals(StringArg("--mode"), "tree", StringComparison.OrdinalIgnoreCase);

var counter = new FrameCounter { Rows = rows, Panels = panels, Tree = tree };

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

string Summary()
{
    var elapsedSeconds = Stopwatch.GetElapsedTime(counter.StartTimestamp).TotalSeconds;
    return $"mode={(tree ? $"tree panels={panels}" : "flat")} rows={rows} seconds={elapsedSeconds:F1} " +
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
