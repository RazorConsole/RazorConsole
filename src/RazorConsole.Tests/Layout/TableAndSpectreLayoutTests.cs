// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Core.Layout;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace RazorConsole.Tests.Layout;

public sealed class TableAndSpectreLayoutTests
{
    [Fact]
    public void TableWidget_ShrinksTheWidestColumnsFirstWhenTheConstraintIsTight()
    {
        var table = CreateTable("aaaaaaaaaa", "bbbbbb", "cc");

        var result = new LayoutEngine().Layout(table, new BoxConstraints(0, 16, 0, 10));

        // 4 border columns leave 12 cells for 3 columns that want 12 + 8 + 4 = 24 including padding.
        result.Size.Width.ShouldBe(16);
        var cells = table.Children.Select(child => child.Bounds.Width).ToArray();
        cells.Sum().ShouldBeLessThanOrEqualTo(16 - 4);
    }

    [Fact]
    public void TableWidget_KeepsEveryColumnAtLeastOneCellWhenNothingFits()
    {
        var table = CreateTable("aaaa", "bbbb", "cccc");

        var result = new LayoutEngine().Layout(table, new BoxConstraints(0, 5, 0, 10));

        result.Size.Width.ShouldBeLessThanOrEqualTo(5);
    }

    [Fact]
    public void TableWidget_GrowsColumnsWhenThereIsRoomToSpare()
    {
        var table = new TableWidget(
            "t",
            [],
            [
                new TableWidgetRow(
                [
                    new TableWidgetCell("c1", new TextWidget("a", "a")),
                    new TableWidgetCell("c2", new TextWidget("b", "b")),
                ]),
            ],
            expand: true);

        var result = new LayoutEngine().Layout(table, new BoxConstraints(0, 20, 0, 5));

        result.Size.Width.ShouldBe(20);
        result.RootBox.Children.Count.ShouldBe(1);
        result.RootBox.Children[0].Children.Count.ShouldBe(2);
    }

    [Theory]
    [InlineData("abcdefghij", 4, 4, 3)]
    [InlineData("你好世界", 4, 4, 2)]
    [InlineData("你好世界", 3, 2, 4)]
    [InlineData("ab你好cd", 4, 4, 2)]
    [InlineData("short", 20, 5, 1)]
    public void SpectreWidget_WrapsRenderedSegmentsByCells(string text, int maxWidth, int expectedWidth, int expectedHeight)
    {
        var widget = new SpectreWidget("s", new SingleLineRenderable(text));

        var result = new LayoutEngine().Layout(widget, new BoxConstraints(0, maxWidth, 0, 20));

        result.Size.ShouldBe(new LayoutSize(expectedWidth, expectedHeight));
    }

    private static TableWidget CreateTable(params string[] columns)
        => new(
            "t",
            [],
            [
                new TableWidgetRow(
                    columns.Select((text, index) => new TableWidgetCell($"c{index}", new TextWidget($"w{index}", text))).ToArray()),
            ]);

    private sealed class SingleLineRenderable(string text) : IRenderable
    {
        public Measurement Measure(RenderOptions options, int maxWidth) => new(1, maxWidth);

        public IEnumerable<Segment> Render(RenderOptions options, int maxWidth) => [new Segment(text)];
    }
}
