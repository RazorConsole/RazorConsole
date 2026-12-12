// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Core.Layout;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace RazorConsole.Tests.Layout;

public sealed class TerminalCanvasTests
{
    [Fact]
    public void Write_WritesTextAtCoordinates()
    {
        var canvas = new TerminalCanvas(8, 2);

        canvas.Write(2, 1, "abc");

        canvas[2, 1].Text.ShouldBe("a");
        canvas[3, 1].Text.ShouldBe("b");
        canvas[4, 1].Text.ShouldBe("c");
    }

    [Fact]
    public void Write_ClipsTextOutsideCanvas()
    {
        var canvas = new TerminalCanvas(3, 1);

        canvas.Write(-1, 0, "abcd");

        canvas[0, 0].Text.ShouldBe("b");
        canvas[1, 0].Text.ShouldBe("c");
        canvas[2, 0].Text.ShouldBe("d");
    }

    [Theory]
    [InlineData(0, null, "abcde   ")]
    [InlineData(5, null, "     abc")]
    [InlineData(-2, null, "cde     ")]
    [InlineData(1, 3, " abc    ")]
    [InlineData(-2, 3, "c       ")]
    public void Write_LimitsAsciiTextToCanvasAndMaxWidth(int x, int? maxWidth, string expected)
    {
        var canvas = new TerminalCanvas(8, 1);

        canvas.Write(x, 0, "abcde", maxWidth);

        Row(canvas).ShouldBe(expected);
    }

    [Fact]
    public void Write_LimitsAsciiTextToClip()
    {
        var canvas = new TerminalCanvas(8, 1);

        using (canvas.PushClip(new LayoutRect(2, 0, 3, 1)))
        {
            canvas.Write(0, 0, "abcdefgh");
        }

        Row(canvas).ShouldBe("  cde   ");
    }

    [Fact]
    public void Write_KeepsCombiningMarkInTheCellOfItsAsciiBase()
    {
        var canvas = new TerminalCanvas(3, 1);

        canvas.Write(0, 0, "e\u0301x");

        canvas[0, 0].Text.ShouldBe("e\u0301");
        canvas[1, 0].Text.ShouldBe("x");
        canvas[2, 0].Text.ShouldBe(" ");
    }

    private static string Row(TerminalCanvas canvas)
        => string.Concat(Enumerable.Range(0, canvas.Width).Select(x => canvas[x, 0].Text));

    [Fact]
    public void Fill_ClipsRectAndAppliesStyle()
    {
        var canvas = new TerminalCanvas(4, 2);
        var style = new Style(foreground: Color.Red);

        canvas.Fill(new LayoutRect(2, 0, 10, 2), '#', style);

        canvas[1, 0].Text.ShouldBe(" ");
        canvas[2, 0].Text.ShouldBe("#");
        canvas[2, 0].Style.ShouldBe(style);
        canvas[3, 1].Text.ShouldBe("#");
    }

    [Fact]
    public void ToRenderable_RendersPrecomputedCanvasRows()
    {
        var canvas = new TerminalCanvas(5, 2);
        canvas.Write(0, 0, "hello");
        canvas.Write(1, 1, "x");

        var text = RenderToText(canvas.ToRenderable(), maxWidth: 5);

        text.ShouldBe("hello\n x   ");
    }

    [Fact]
    public void ToRenderable_ClipsToMaxWidth()
    {
        var canvas = new TerminalCanvas(5, 1);
        canvas.Write(0, 0, "hello");

        var text = RenderToText(canvas.ToRenderable(), maxWidth: 3);

        text.ShouldBe("hel");
    }

    [Fact]
    public void WriteSegments_KeepsLinks_InCellsAndRenderedSegments()
    {
        var canvas = new TerminalCanvas(5, 1);

        canvas.WriteSegments(0, 0, [new Segment("ab", Style.Plain, new Link("https://e.x/a")), new Segment(" c")]);

        canvas[0, 0].Link.ShouldBe("https://e.x/a");
        canvas[1, 0].Link.ShouldBe("https://e.x/a");
        canvas[2, 0].Link.ShouldBeNull();
        var segments = canvas.ToRenderable().Render(CreateOptions(5), 5).ToArray();
        (segments[0].Text, segments[0].Link?.Url).ShouldBe(("ab", "https://e.x/a"));
        segments.Skip(1).ShouldAllBe(segment => segment.Link == null);
    }

    private static RenderOptions CreateOptions(int maxWidth)
        => new(AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(TextWriter.Null),
        }).Profile.Capabilities, new Spectre.Console.Size(maxWidth, 25));

    private static string RenderToText(IRenderable renderable, int maxWidth)
    {
        var segments = renderable.Render(CreateOptions(maxWidth), maxWidth);
        return string.Concat(segments.Select(segment => segment.IsLineBreak ? "\n" : segment.Text));
    }
}
