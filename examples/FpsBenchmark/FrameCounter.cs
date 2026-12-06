// Copyright (c) RazorConsole. All rights reserved.

using System.Diagnostics;

namespace FpsBenchmark;

/// <summary>Counts frames that were actually rendered to the live display.</summary>
public sealed class FrameCounter
{
    private long _frames;
    private long _writes;
    public int Rows { get; init; }

    public int Panels { get; init; }

    public int Items { get; init; } = 1000;

    public string Text { get; init; } = "ascii";

    public bool Churn { get; init; }

    /// <summary>Gets the scenario: <c>flat</c>, <c>tree</c>, <c>markdown</c>, <c>list</c> or <c>table</c>.</summary>
    public string Mode { get; init; } = "flat";

    public long Frames => Interlocked.Read(ref _frames);

    public long StartTimestamp { get; } = Stopwatch.GetTimestamp();

    public void RecordFrame() => Interlocked.Increment(ref _frames);

    public long Writes => Interlocked.Read(ref _writes);

    public void RecordWrite() => Interlocked.Increment(ref _writes);
}
