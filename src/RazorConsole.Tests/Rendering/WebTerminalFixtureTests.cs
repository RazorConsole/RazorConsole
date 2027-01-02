// Copyright (c) RazorConsole. All rights reserved.

using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using RazorConsole.Core.Layout;
using RazorConsole.Core.Rendering;
using RazorConsole.Testing.Vt;
using Spectre.Console;

namespace RazorConsole.Tests.Rendering;

/// <summary>
/// Keeps the fixture that compares the website's xterm.js terminal with <see cref="VtEmulator"/> current: the ANSI of a
/// sequence of frames, and the screen each one leaves. <c>website/workbench/tests/ansiFrames.test.ts</c> feeds the
/// same ANSI to xterm.js and expects the same screens.
/// </summary>
/// <remarks>
/// After an intended change of the ANSI output, run this test with <c>RAZORCONSOLE_UPDATE_WEB_TERMINAL_FIXTURE</c> set
/// to the path of <c>website/workbench/tests/fixtures/ansi-frames.json</c>.
/// </remarks>
public sealed class WebTerminalFixtureTests
{
    private const int Width = 24;
    private const int Height = 6;
    private const string UpdateVariable = "RAZORCONSOLE_UPDATE_WEB_TERMINAL_FIXTURE";

    private static readonly JsonSerializerOptions JsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // Two cells each, written at even columns, so a write never covers half of a wide grapheme.
    private static readonly string[] Texts = ["ab", "# ", "  ", "工", "é1", "👋", "✅", "│─", "🫠", "🫡", "✌️", "❤️", "👍🏽", "👨‍👩‍👧"];

    [Fact]
    public async Task Fixture_MatchesTheEncoderAndTheEmulator()
    {
        var actual = await CreateFixtureAsync();
        if (Environment.GetEnvironmentVariable(UpdateVariable) is { Length: > 0 } target)
        {
            await File.WriteAllTextAsync(target, actual, TestContext.Current.CancellationToken);
            return;
        }

        var committed = await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "ansi-frames.json"), TestContext.Current.CancellationToken);
        actual.ShouldBe(committed.ReplaceLineEndings("\n"), $"Set {UpdateVariable} to update the fixture.");
    }

    private static async Task<string> CreateFixtureAsync()
    {
        var random = new Random(516);
        var ansi = string.Empty;
        var options = new ConsoleLiveDisplayOptions { EnableMouseEvents = true };
        await using var terminal = new AnsiTextTerminal(options, Width, Height, text => ansi += text);
        var emulator = new VtEmulator(Width, Height);
        var canvas = new TerminalCanvas(Width, Height);
        var lines = new List<string>();

        for (var step = 0; step < 12; step++)
        {
            for (var i = 0; i < (step == 0 ? 40 : 6); i++)
            {
                canvas.Write(
                    2 * random.Next(Width / 2), random.Next(Height), Texts[random.Next(Texts.Length)], RandomStyle(random));
            }

            ansi = string.Empty;
            var frame = AnsiFrameEncoderTests.Frame(canvas, step);
            await terminal.PresentAsync(frame, TestContext.Current.CancellationToken);
            emulator.Feed(ansi);
            AnsiFrameEncoderTests.ShouldShow(emulator, frame, $"step {step}");
            lines.Add(JsonSerializer.Serialize(new { ansi, rows = Rows(emulator.CreateFrame(1, DateTimeOffset.UnixEpoch)) }, JsonOptions));
        }

        return $"{{\"cols\":{Width},\"rows\":{Height},\"frames\":[\n{string.Join(",\n", lines)}\n]}}\n";
    }

    // One "text|style" entry per grapheme; the second half of a wide one is left out.
    private static string[][] Rows(TerminalFrame screen)
        => [.. Enumerable.Range(0, screen.Height).Select(y => Enumerable.Range(0, screen.Width)
            .Where(x => !screen[x, y].IsContinuation)
            .Select(x => $"{screen[x, y].Text}|{Describe(screen[x, y].CellStyle)}")
            .ToArray())];

    private static string Describe(CellStyle style)
        => string.Create(CultureInfo.InvariantCulture, $"{style.Foreground},{style.Background},{(int)style.Decoration}");

    private static Style? RandomStyle(Random random)
        => random.Next(4) switch
        {
            0 => (Style?)null,
            1 => new Style(Color.FromInt32(random.Next(256)), Color.FromInt32(random.Next(16))),
            2 => new Style(new Color((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256))),
            // Without rapid blink, which xterm.js does not tell apart from slow blink.
            _ => new Style(Color.Default, new Color(10, 20, 30), (Decoration)(1 << random.Next(7))),
        };
}
