// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Core.Layout;

namespace RazorConsole.Tests.Layout;

public sealed class WidgetChildCacheTests
{
    private static readonly IReadOnlyDictionary<string, string?> Absolute =
        new Dictionary<string, string?> { ["position"] = "absolute" };

    [Fact]
    public void PaintOrderChildren_SortsByZIndexAndKeepsTreeOrderForTies()
    {
        var a = new TextWidget("a", "a", zIndex: 2);
        var b = new TextWidget("b", "b", zIndex: 0);
        var c = new TextWidget("c", "c", zIndex: 2);
        var d = new TextWidget("d", "d", zIndex: 1);
        var e = new TextWidget("e", "e", zIndex: 0);
        var stack = new StackWidget("s", [a, b, c, d, e]);

        stack.PaintOrderChildren.ShouldBe([b, e, d, a, c]);
        stack.Children.ShouldBe([a, b, c, d, e]);
    }

    [Fact]
    public void PaintOrderChildren_ReturnsTheChildrenWhenAlreadyOrdered()
    {
        var children = new Widget[] { new TextWidget("a", "a"), new TextWidget("b", "b", zIndex: 1) };
        var flex = new FlexWidget("f", children);

        flex.PaintOrderChildren.ShouldBeSameAs(children);
    }

    [Fact]
    public void FlowChildren_LeavesOutAbsolutelyPositionedChildren()
    {
        var first = new TextWidget("a", "a");
        var overlay = new TextWidget("o", "o", attributes: Absolute);
        var last = new TextWidget("b", "b");
        var flex = new FlexWidget("f", [first, overlay, last]);

        flex.FlowChildren.ShouldBe([first, last]);
        overlay.IsAbsolutePositioned.ShouldBeTrue();
        first.IsAbsolutePositioned.ShouldBeFalse();
    }

    [Fact]
    public void Flags_ReadTheLayoutAttributesCaseInsensitively()
    {
        var attributes = new Dictionary<string, string?>
        {
            ["data-expand"] = "True",
            ["data-fill-width"] = "true",
            ["data-fill-height"] = "false",
        };

        var widget = new TextWidget("t", "t", attributes: attributes);

        widget.IsExpand.ShouldBeTrue();
        widget.IsFillWidth.ShouldBeTrue();
        widget.IsFillHeight.ShouldBeFalse();
    }

    [Fact]
    public void Layout_PlacesExpandingAndAbsoluteChildrenAsBefore()
    {
        var fixedChild = new TextWidget("a", "ab");
        var expanding = new TextWidget("b", "x", attributes: new Dictionary<string, string?> { ["data-expand"] = "true" });
        var overlay = new TextWidget("o", "ov", attributes: new Dictionary<string, string?> { ["position"] = "absolute", ["left"] = "1", ["top"] = "0" });
        var flex = new FlexWidget("f", [fixedChild, expanding, overlay], gap: 1, fillWidth: true);

        var result = new LayoutEngine().Layout(flex, new BoxConstraints(0, 10, 0, 3));

        fixedChild.Bounds.ShouldBe(new LayoutRect(0, 0, 2, 1));
        expanding.Bounds.ShouldBe(new LayoutRect(3, 0, 7, 1));
        overlay.Bounds.ShouldBe(new LayoutRect(1, 0, 2, 1));
        result.Size.Width.ShouldBe(10);
    }
}
