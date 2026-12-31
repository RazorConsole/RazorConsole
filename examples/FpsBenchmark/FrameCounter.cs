// Copyright (c) RazorConsole. All rights reserved.

using System.Diagnostics;

namespace FpsBenchmark;

/// <summary>Counts frames that were actually rendered to the live display.</summary>
public sealed class FrameCounter
{
    private const int MaxSamples = 5_000_000;

    private readonly object _sync = new();
    private readonly List<long> _intervals = [];
    private long _frames;
    private long _writes;
    private long _lastFrameTimestamp;
    private long _baselineAllocated;
    private long _baselineFrames;
    private int _baselineGen0;
    private int _baselineGen1;
    private int _baselineGen2;

    public int Rows { get; init; }

    public int Panels { get; init; }

    public int Dirty { get; init; } = int.MaxValue;

    public int Items { get; init; } = 1000;

    public string Text { get; init; } = "ascii";

    public bool Churn { get; init; }

    /// <summary>Gets the scenario: <c>flat</c>, <c>tree</c>, <c>markdown</c>, <c>list</c> or <c>table</c>.</summary>
    public string Mode { get; init; } = "flat";

    public long Frames => Interlocked.Read(ref _frames);

    public long StartTimestamp { get; } = Stopwatch.GetTimestamp();

    public long Writes => Interlocked.Read(ref _writes);

    public void RecordWrite() => Interlocked.Increment(ref _writes);

    public void RecordFrame()
    {
        var now = Stopwatch.GetTimestamp();
        var frames = Interlocked.Increment(ref _frames);
        lock (_sync)
        {
            if (_lastFrameTimestamp == 0)
            {
                // Measure allocations and collections from the first frame, so startup is not charged to the frames.
                _baselineAllocated = GC.GetTotalAllocatedBytes(precise: false);
                _baselineFrames = frames;
                _baselineGen0 = GC.CollectionCount(0);
                _baselineGen1 = GC.CollectionCount(1);
                _baselineGen2 = GC.CollectionCount(2);
            }
            else if (_intervals.Count < MaxSamples)
            {
                _intervals.Add(now - _lastFrameTimestamp);
            }

            _lastFrameTimestamp = now;
        }
    }

    /// <summary>Gets frame time percentiles and allocation figures for the frames recorded so far.</summary>
    public FrameStats GetStats()
    {
        long[] intervals;
        long baselineAllocated;
        long baselineFrames;
        int gen0;
        int gen1;
        int gen2;
        lock (_sync)
        {
            intervals = [.. _intervals];
            baselineAllocated = _baselineAllocated;
            baselineFrames = _baselineFrames;
            gen0 = _baselineGen0;
            gen1 = _baselineGen1;
            gen2 = _baselineGen2;
        }

        Array.Sort(intervals);
        var frames = Frames;
        var measuredFrames = Math.Max(1, frames - baselineFrames);
        var allocated = baselineFrames == 0 ? 0 : GC.GetTotalAllocatedBytes(precise: false) - baselineAllocated;

        return new FrameStats(
            Percentile(intervals, 0.50),
            Percentile(intervals, 0.95),
            (double)allocated / measuredFrames,
            baselineFrames == 0 ? 0 : GC.CollectionCount(0) - gen0,
            baselineFrames == 0 ? 0 : GC.CollectionCount(1) - gen1,
            baselineFrames == 0 ? 0 : GC.CollectionCount(2) - gen2);
    }

    private static double Percentile(long[] sortedIntervals, double percentile)
    {
        if (sortedIntervals.Length == 0)
        {
            return 0;
        }

        var index = (int)Math.Ceiling(percentile * sortedIntervals.Length) - 1;
        var ticks = sortedIntervals[Math.Clamp(index, 0, sortedIntervals.Length - 1)];
        return ticks * 1000.0 / Stopwatch.Frequency;
    }
}

/// <summary>Frame time percentiles (milliseconds between two consecutive frames) and allocations per frame.</summary>
public readonly record struct FrameStats(
    double FrameMsP50,
    double FrameMsP95,
    double AllocatedBytesPerFrame,
    int Gen0Collections,
    int Gen1Collections,
    int Gen2Collections);
