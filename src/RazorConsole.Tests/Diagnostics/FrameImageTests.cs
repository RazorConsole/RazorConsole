// Copyright (c) RazorConsole. All rights reserved.

using System.Xml.Linq;
using RazorConsole.Core.Diagnostics;
using RazorConsole.Core.Diagnostics.Imaging;
using RazorConsole.Core.Diagnostics.Protocol;
using RazorConsole.Core.Layout;
using Spectre.Console;

namespace RazorConsole.Tests.Diagnostics;

/// <summary>
/// The frame scene and its SVG: styles, wide graphemes, links and the cursor.
/// </summary>
public sealed class FrameImageTests
{
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";

    private static IReadOnlyList<IReadOnlyList<ScreenCell>> Rows(params TerminalCell[][] rows)
        => rows.Select(row => (IReadOnlyList<ScreenCell>)row.Select(DiagnosticsScreenReader.ToScreenCell).ToList()).ToList();

    private static TerminalCell[] Plain(string text) => text.Select(c => new TerminalCell(c.ToString(), null)).ToArray();

    private static TerminalCell[] Styled(string text, Style style) => text.Select(c => new TerminalCell(c.ToString(), style)).ToArray();

    [Fact]
    public void PlainText_BecomesOneRunPerWord_AtAbsolutePositions()
    {
        var scene = FrameSceneBuilder.Build(Rows(Plain("ab  cd")));

        scene.Columns.ShouldBe(6);
        scene.Rows.ShouldBe(1);
        scene.Ops.OfType<FillRectOp>().ShouldBeEmpty();
        scene.Ops.OfType<TextRunOp>().Select(run => (run.Column, run.Columns, run.Text))
            .ShouldBe([(0, 2, "ab"), (4, 2, "cd")]);
    }

    [Fact]
    public void Backgrounds_MergeIntoOneRectPerRun()
    {
        var blue = new Style(background: Color.Blue);
        var scene = FrameSceneBuilder.Build(Rows([.. Styled("abc", blue), .. Plain("d"), .. Styled("e", blue)]));

        scene.Ops.OfType<FillRectOp>().Select(fill => (fill.Column, fill.Columns, fill.Color))
            .ShouldBe([(0, 3, "#0000ff"), (4, 1, "#0000ff")]);
    }

    [Fact]
    public void StyleChange_SplitsTheTextRun()
    {
        var scene = FrameSceneBuilder.Build(Rows([.. Styled("ab", new Style(Color.Red)), .. Styled("cd", new Style(Color.Red, decoration: Decoration.Bold))]));

        scene.Ops.OfType<TextRunOp>().Select(run => (run.Text, run.Bold))
            .ShouldBe([("ab", false), ("cd", true)]);
    }

    [Fact]
    public void WideGrapheme_IsItsOwnRun_AndSpansTwoColumns()
    {
        var wide = new[] { new TerminalCell("日", null), new TerminalCell(string.Empty, null) };
        var scene = FrameSceneBuilder.Build(Rows([.. Plain("a"), .. wide, .. Plain("b")]));

        scene.Columns.ShouldBe(4);
        scene.Ops.OfType<TextRunOp>().Select(run => (run.Column, run.Columns, run.Text))
            .ShouldBe([(0, 1, "a"), (1, 2, "日"), (3, 1, "b")]);
    }

    [Fact]
    public void Invert_SwapsColors_AndDimMovesTheForegroundTowardTheBackground()
    {
        var inverted = FrameSceneBuilder.Build(Rows(Styled("x", new Style(Color.Red, Color.Blue, Decoration.Invert))));
        inverted.Ops.OfType<FillRectOp>().Single().Color.ShouldBe("#ff0000");
        inverted.Ops.OfType<TextRunOp>().Single().Color.ShouldBe("#0000ff");

        var dimmed = FrameSceneBuilder.Build(Rows(Styled("x", new Style(Color.White, Color.Black, Decoration.Dim))));
        dimmed.Ops.OfType<TextRunOp>().Single().Color.ShouldBe("#808080");
    }

    [Fact]
    public void Conceal_DrawsNoText_AndUnderlineAndStrikethroughDrawLines()
    {
        var concealed = FrameSceneBuilder.Build(Rows(Styled("abc", new Style(decoration: Decoration.Conceal))));
        concealed.Ops.OfType<TextRunOp>().ShouldBeEmpty();

        var lined = FrameSceneBuilder.Build(Rows(Styled("ab", new Style(decoration: Decoration.Underline | Decoration.Strikethrough))));
        lined.Ops.OfType<LineOp>().Select(line => (line.Column, line.Columns, line.Strikethrough))
            .ShouldBe([(0, 2, false), (0, 2, true)], ignoreOrder: true);
    }

    [Fact]
    public void Links_MergeAdjacentCellsWithTheSameTarget()
    {
        var cells = "abcd".Select((c, i) => new TerminalCell(c.ToString(), new Style(Color.Red), i < 3 ? "https://a.test" : "https://b.test")).ToArray();
        var scene = FrameSceneBuilder.Build(Rows(cells));

        scene.Ops.OfType<LinkAreaOp>().Select(link => (link.Column, link.Columns, link.Uri))
            .ShouldBe([(0, 3, "https://a.test"), (3, 1, "https://b.test")]);
    }

    [Fact]
    public void Cursor_IsDrawnOnlyInsideTheScreen()
    {
        FrameSceneBuilder.Build(Rows(Plain("ab")), (1, 0)).Ops.OfType<CursorOp>().Single().Column.ShouldBe(1);
        FrameSceneBuilder.Build(Rows(Plain("ab")), (5, 0)).Ops.OfType<CursorOp>().ShouldBeEmpty();
        FrameSceneBuilder.Build(Rows(Plain("ab")), null).Ops.OfType<CursorOp>().ShouldBeEmpty();
    }

    [Fact]
    public void Svg_IsWellFormed_AndPlacesEveryCellOnTheGrid()
    {
        var scheme = FrameColorScheme.Default;
        var red = new Style(Color.Red, Color.Blue);
        var wide = new[] { new TerminalCell("日", red), new TerminalCell(string.Empty, red) };
        var scene = FrameSceneBuilder.Build(Rows(
            [.. Styled("<&>", red), .. wide, .. Plain(" ok")],
            Plain("line two")));

        var document = XDocument.Parse(SvgFrameWriter.Write(scene));

        var root = document.Root.ShouldNotBeNull();
        root.Attribute("width")!.Value.ShouldBe((scene.Columns * scheme.CellWidth).ToString(System.Globalization.CultureInfo.InvariantCulture));
        root.Attribute("height")!.Value.ShouldBe((2 * scheme.CellHeight).ToString(System.Globalization.CultureInfo.InvariantCulture));

        var texts = root.Descendants(Svg + "text").ToList();
        texts.Select(text => text.Value).ShouldBe(["<&>", "日", "ok", "line", "two"]);
        texts.Select(text => text.Attribute("x")!.Value).ShouldBe(
            new[] { 0, 3, 6, 0, 5 }.Select(column => (column * scheme.CellWidth).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        texts[0].Attribute("fill")!.Value.ShouldBe("#ff0000");
        texts[1].Attribute("textLength")!.Value.ShouldBe((2 * scheme.CellWidth).ToString(System.Globalization.CultureInfo.InvariantCulture));
        root.Descendants(Svg + "rect").Any(rect => rect.Attribute("fill")?.Value == "#0000ff").ShouldBeTrue();
    }

    [Fact]
    public void Svg_DropsCharactersXmlCannotHold()
    {
        var cells = new[] { new TerminalCell("a", null), new TerminalCell("\u0001", null), new TerminalCell("\ud800", null), new TerminalCell("b", null) };
        var svg = SvgFrameWriter.Write(FrameSceneBuilder.Build(Rows(cells)));

        XDocument.Parse(svg).Descendants(Svg + "text").Select(text => text.Value).ShouldBe(["a", "b"]);
    }

    [Fact]
    public void Svg_WrapsLinksInAnchors_AndDrawsTheCursor()
    {
        var cells = new[] { new TerminalCell("a", new Style(Color.Red), "https://x.test/?a=1&b=2") };
        var document = XDocument.Parse(SvgFrameWriter.Write(FrameSceneBuilder.Build(Rows(cells), (0, 0))));

        document.Descendants(Svg + "a").Single().Attribute("href")!.Value.ShouldBe("https://x.test/?a=1&b=2");
        document.Descendants(Svg + "rect").Any(rect => rect.Attribute("stroke") is not null).ShouldBeTrue();
    }
}
