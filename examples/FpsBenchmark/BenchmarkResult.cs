// Copyright (c) RazorConsole. All rights reserved.

using System.Globalization;
using System.Text.Json;

namespace FpsBenchmark;

/// <summary>The outcome of one benchmark run, or the median of several runs.</summary>
public sealed record BenchmarkResult
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public string Mode { get; init; } = "flat";

    public string Text { get; init; } = "ascii";

    public bool Churn { get; init; }

    public int Rows { get; init; }

    public int Panels { get; init; }

    public int Items { get; init; }

    /// <summary>Gets the fixed terminal size as <c>WxH</c>, or <c>auto</c> when the real console size is used.</summary>
    public string Size { get; init; } = "auto";

    public int Runs { get; init; } = 1;

    public double Seconds { get; init; }

    public long Frames { get; init; }

    public long Writes { get; init; }

    public double RenderFps { get; init; }

    public double DrawnFps { get; init; }

    public double DrawnFpsMin { get; init; }

    public double DrawnFpsMax { get; init; }

    public double FrameMsP50 { get; init; }

    public double FrameMsP95 { get; init; }

    public double AllocatedBytesPerFrame { get; init; }

    /// <summary>Gets the number of key presses measured in the <c>input</c> scenario.</summary>
    public int Keys { get; init; }

    /// <summary>Gets the milliseconds from a key press to the frame that shows it (median), in the <c>input</c> scenario.</summary>
    public double InputMsP50 { get; init; }

    public double InputMsP95 { get; init; }

    public double InputMsMax { get; init; }

    public int Gen0Collections { get; init; }

    public int Gen1Collections { get; init; }

    public int Gen2Collections { get; init; }

    /// <summary>Combines runs of the same scenario: the median of every figure, and the range of the drawn FPS.</summary>
    public static BenchmarkResult Combine(IReadOnlyList<BenchmarkResult> runs)
    {
        var first = runs[0];
        return first with
        {
            Runs = runs.Count,
            Seconds = Median(runs, r => r.Seconds),
            Frames = (long)Median(runs, r => r.Frames),
            Writes = (long)Median(runs, r => r.Writes),
            RenderFps = Median(runs, r => r.RenderFps),
            DrawnFps = Median(runs, r => r.DrawnFps),
            DrawnFpsMin = runs.Min(r => r.DrawnFps),
            DrawnFpsMax = runs.Max(r => r.DrawnFps),
            FrameMsP50 = Median(runs, r => r.FrameMsP50),
            FrameMsP95 = Median(runs, r => r.FrameMsP95),
            AllocatedBytesPerFrame = Median(runs, r => r.AllocatedBytesPerFrame),
            Keys = (int)Median(runs, r => r.Keys),
            InputMsP50 = Median(runs, r => r.InputMsP50),
            InputMsP95 = Median(runs, r => r.InputMsP95),
            InputMsMax = Median(runs, r => r.InputMsMax),
            Gen0Collections = (int)Median(runs, r => r.Gen0Collections),
            Gen1Collections = (int)Median(runs, r => r.Gen1Collections),
            Gen2Collections = (int)Median(runs, r => r.Gen2Collections),
        };
    }

    public string ToText()
    {
        var detail = Mode switch
        {
            "tree" => $"tree panels={Panels}",
            "list" => $"list items={Items}",
            _ => Mode,
        };

        if (Mode == "input")
        {
            return $"mode=input keys={Keys} panels={Panels} size={Size} runs={Runs} " +
                $"inputMs(p50/p95/max)={Culture(InputMsP50, "F3")}/{Culture(InputMsP95, "F3")}/{Culture(InputMsMax, "F3")} " +
                $"allocPerKey={F1(AllocatedBytesPerFrame / 1024)}KB gc(0/1/2)={Gen0Collections}/{Gen1Collections}/{Gen2Collections}";
        }

        var drawn = Runs > 1
            ? $"drawnFps={F1(DrawnFps)} (min {F1(DrawnFpsMin)}, max {F1(DrawnFpsMax)})"
            : $"drawnFps={F1(DrawnFps)}";
        return $"mode={detail} text={Text} churn={Churn} rows={Rows} size={Size} runs={Runs} seconds={F1(Seconds)} " +
            $"renderFps={F1(RenderFps)} {drawn} frames={Frames} writes={Writes} " +
            $"frameMs(p50/p95)={Culture(FrameMsP50, "F3")}/{Culture(FrameMsP95, "F3")} " +
            $"allocPerFrame={F1(AllocatedBytesPerFrame / 1024)}KB gc(0/1/2)={Gen0Collections}/{Gen1Collections}/{Gen2Collections}";
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public string ToCsv() => CsvHeader + Environment.NewLine + CsvRow();

    private static string CsvHeader
        => "mode,text,churn,rows,panels,items,size,runs,seconds,frames,writes,renderFps,drawnFps,drawnFpsMin,drawnFpsMax,frameMsP50,frameMsP95,allocatedBytesPerFrame,keys,inputMsP50,inputMsP95,inputMsMax,gen0,gen1,gen2";

    private static double Median(IReadOnlyList<BenchmarkResult> runs, Func<BenchmarkResult, double> selector)
    {
        var values = runs.Select(selector).Order().ToArray();
        var middle = values.Length / 2;
        return values.Length % 2 == 1 ? values[middle] : (values[middle - 1] + values[middle]) / 2;
    }

    private static string F1(double value) => value.ToString("F1", CultureInfo.InvariantCulture);

    private static string Culture(double value, string format) => value.ToString(format, CultureInfo.InvariantCulture);

    private string CsvRow()
        => string.Join(
            ',',
            Mode,
            Text,
            Churn.ToString(CultureInfo.InvariantCulture),
            Rows.ToString(CultureInfo.InvariantCulture),
            Panels.ToString(CultureInfo.InvariantCulture),
            Items.ToString(CultureInfo.InvariantCulture),
            Size,
            Runs.ToString(CultureInfo.InvariantCulture),
            Culture(Seconds, "F3"),
            Frames.ToString(CultureInfo.InvariantCulture),
            Writes.ToString(CultureInfo.InvariantCulture),
            Culture(RenderFps, "F3"),
            Culture(DrawnFps, "F3"),
            Culture(DrawnFpsMin, "F3"),
            Culture(DrawnFpsMax, "F3"),
            Culture(FrameMsP50, "F4"),
            Culture(FrameMsP95, "F4"),
            Culture(AllocatedBytesPerFrame, "F1"),
            Keys.ToString(CultureInfo.InvariantCulture),
            Culture(InputMsP50, "F4"),
            Culture(InputMsP95, "F4"),
            Culture(InputMsMax, "F4"),
            Gen0Collections.ToString(CultureInfo.InvariantCulture),
            Gen1Collections.ToString(CultureInfo.InvariantCulture),
            Gen2Collections.ToString(CultureInfo.InvariantCulture));
}
