// Copyright (c) RazorConsole. All rights reserved.

using System.Globalization;
using System.Text.Json;
using RazorConsole.Cli.Host;
using RazorConsole.Testing.Vt;

namespace RazorConsole.Tests.Cli;

/// <summary>
/// Recordings of a session: a file that replays to the same screen the session ended on, from the whole session, a
/// recent stretch or an explicit start and stop.
/// </summary>
public sealed class SessionRecorderTests
{
    private const int Width = 40;
    private const int Height = 8;

    /// <summary>
    /// Draws line <paramref name="n"/> at its own row with a color, the way an app that addresses the cursor does.
    /// </summary>
    private static string Line(int n) => string.Create(CultureInfo.InvariantCulture, $"\u001b[{(n % Height) + 1};1H\u001b[3{(n % 7) + 1}mline {n}\u001b[0m");

    private static async Task<(SessionRecorder Recorder, ManualTime Time, VtEmulator Reference)> StartAsync()
    {
        var time = new ManualTime();
        var recorder = new SessionRecorder(Width, Height, time);
        await recorder.SaveLastAsync(TimeSpan.FromSeconds(1));
        return (recorder, time, new VtEmulator(Width, Height));
    }

    private static void Write(SessionRecorder recorder, ManualTime time, VtEmulator reference, string data, double advanceSeconds = 1)
    {
        time.Advance(TimeSpan.FromSeconds(advanceSeconds));
        recorder.Output(data);
        reference.Feed(data);
    }

    private static VtEmulator Replay(CastDocument document)
    {
        var lines = document.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        using var header = JsonDocument.Parse(lines[0]);
        header.RootElement.GetProperty("version").GetInt32().ShouldBe(3);
        var term = header.RootElement.GetProperty("term");
        var emulator = new VtEmulator(term.GetProperty("cols").GetInt32(), term.GetProperty("rows").GetInt32());
        foreach (var line in lines.Skip(1))
        {
            using var item = JsonDocument.Parse(line);
            var parts = item.RootElement.EnumerateArray().ToArray();
            parts[0].GetDouble().ShouldBeGreaterThanOrEqualTo(0);
            var data = parts[2].GetString()!;
            switch (parts[1].GetString())
            {
                case "o":
                    emulator.Feed(data);
                    break;
                case "r":
                    var size = data.Split('x');
                    emulator.Resize(int.Parse(size[0], CultureInfo.InvariantCulture), int.Parse(size[1], CultureInfo.InvariantCulture));
                    break;
            }
        }

        return emulator;
    }

    private static void ShouldShowTheSameScreen(VtEmulator replayed, VtEmulator reference)
    {
        var expected = reference.CreateFrame(0, DateTimeOffset.UnixEpoch);
        var actual = replayed.CreateFrame(0, DateTimeOffset.UnixEpoch);
        actual.ScreenText.ShouldBe(expected.ScreenText);
        actual.HasSameCells(expected).ShouldBeTrue(actual.ToDiagnosticString());
        actual.CursorX.ShouldBe(expected.CursorX);
        actual.CursorY.ShouldBe(expected.CursorY);
    }

    [Fact]
    public async Task WholeSession_ReplaysToTheSameScreen()
    {
        var (recorder, time, reference) = await StartAsync();
        using var _ = recorder;
        for (var n = 0; n < 12; n++)
        {
            Write(recorder, time, reference, Line(n));
        }

        var document = await recorder.SaveLastAsync(TimeSpan.FromMinutes(10));

        ShouldShowTheSameScreen(Replay(document), reference);
        document.Events.ShouldBe(12);
        document.Duration.ShouldBe(TimeSpan.FromSeconds(12));
    }

    [Fact]
    public async Task RecentStretch_StartsFromTheScreenAsItWas_AndNeverFromLaterThanAsked()
    {
        var (recorder, time, reference) = await StartAsync();
        using var _ = recorder;
        for (var n = 0; n < 60; n++)
        {
            Write(recorder, time, reference, Line(n));
        }

        var document = await recorder.SaveLastAsync(TimeSpan.FromSeconds(10));

        // It starts at a checkpoint no later than 10 s back, and at most one interval earlier than that.
        document.Duration.ShouldBeGreaterThanOrEqualTo(TimeSpan.FromSeconds(10));
        document.Duration.ShouldBeLessThanOrEqualTo(TimeSpan.FromSeconds(10) + SessionRecorder.CheckpointInterval + TimeSpan.FromSeconds(1));
        document.Events.ShouldBeLessThan(60);

        // The lines drawn before the window are on the first screen of the recording.
        ShouldShowTheSameScreen(Replay(document), reference);
    }

    [Fact]
    public async Task StartAndStop_RecordOnlyWhatHappensBetween_FromTheScreenAtStart()
    {
        var (recorder, time, reference) = await StartAsync();
        using var _ = recorder;
        Write(recorder, time, reference, Line(0));
        Write(recorder, time, reference, Line(1));

        (await recorder.StartAsync()).ShouldBeTrue();
        recorder.IsRecording.ShouldBeTrue();
        (await recorder.StartAsync()).ShouldBeFalse();
        Write(recorder, time, reference, Line(2));
        Write(recorder, time, reference, "\u001b[?1049h\u001b[2J\u001b[1;1Hother screen");
        Write(recorder, time, reference, Line(3), 0.5);
        var document = await recorder.StopAsync();

        recorder.IsRecording.ShouldBeFalse();
        var recording = document.ShouldNotBeNull();
        recording.Events.ShouldBe(3);
        recording.Duration.ShouldBe(TimeSpan.FromSeconds(2.5));
        ShouldShowTheSameScreen(Replay(recording), reference);
        (await recorder.StopAsync()).ShouldBeNull();
    }

    [Fact]
    public async Task Resize_IsRecorded_AndReplayedBeforeTheOutputThatFollows()
    {
        var (recorder, time, reference) = await StartAsync();
        using var _ = recorder;
        Write(recorder, time, reference, Line(0));
        time.Advance(TimeSpan.FromSeconds(1));
        recorder.Resize(30, 5);
        reference.Resize(30, 5);
        Write(recorder, time, reference, Line(1));

        var document = await recorder.SaveLastAsync(TimeSpan.FromMinutes(10));

        document.Text.ShouldContain("\"r\",\"30x5\"");
        ShouldShowTheSameScreen(Replay(document), reference);
    }

    [Fact]
    public async Task Restart_ResetsTheScreen_SoOldOutputDoesNotLeakIn()
    {
        var (recorder, time, reference) = await StartAsync();
        using var _ = recorder;
        Write(recorder, time, reference, "\u001b[1;1Hold app");
        time.Advance(TimeSpan.FromSeconds(1));
        recorder.Restart(Width, Height);
        reference = new VtEmulator(Width, Height);
        Write(recorder, time, reference, "\u001b[3;1Hnew app");

        var document = await recorder.SaveLastAsync(TimeSpan.FromMinutes(10));

        document.Text.ShouldContain("\\u001bc");
        ShouldShowTheSameScreen(Replay(document), reference);
    }

    [Fact]
    public async Task Ring_DropsOldOutput_ButKeepsACheckpointBeforeWhatItKeeps()
    {
        var (recorder, time, reference) = await StartAsync();
        using var _ = recorder;
        var total = 0;
        for (var minute = 0; minute < 14; minute++)
        {
            for (var n = 0; n < 6; n++)
            {
                Write(recorder, time, reference, Line(total++), 10);
            }
        }

        var document = await recorder.SaveLastAsync(TimeSpan.FromMinutes(10));

        document.Events.ShouldBeLessThan(total);
        document.Duration.ShouldBeLessThanOrEqualTo(SessionRecorder.RingAge + SessionRecorder.CheckpointInterval + TimeSpan.FromSeconds(10));
        ShouldShowTheSameScreen(Replay(document), reference);
    }

    [Fact]
    public async Task EmptyRecording_IsJustTheScreenAtStart()
    {
        var (recorder, time, _) = await StartAsync();
        using var _ = recorder;
        time.Advance(TimeSpan.FromSeconds(3));

        (await recorder.StartAsync()).ShouldBeTrue();
        var document = (await recorder.StopAsync()).ShouldNotBeNull();

        document.Events.ShouldBe(0);
        document.Duration.ShouldBe(TimeSpan.Zero);
        Replay(document).CreateFrame(0, DateTimeOffset.UnixEpoch).ScreenText.Trim().ShouldBeEmpty();
    }

    private sealed class ManualTime : TimeProvider
    {
        private long _ticks;

        public ManualTime()
            : base()
        {
        }

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);

        public override long GetTimestamp() => Interlocked.Read(ref _ticks);

        public override DateTimeOffset GetUtcNow() => new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    }
}
