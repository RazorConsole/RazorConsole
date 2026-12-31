// Copyright (c) RazorConsole. All rights reserved.

#pragma warning disable BL0006

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using RazorConsole.Core.Layout;
using RazorConsole.Core.Rendering;

namespace RazorConsole.Tests.Rendering;

public sealed class RetainedTreeTests
{
    [Fact]
    public async Task RetainedFrames_MatchAFullLayout_AfterEveryChange()
    {
        using var harness = new RetainedHarness(60, 70);
        var renderer = harness.Renderer;
        var app = new App();
        var snapshot = await renderer.MountComponentAsync(app, ParameterView.Empty, CancellationToken.None);
        harness.AssertMatchesFullLayout(snapshot, "mount");

        (string Name, Action Change)[] steps =
        [
            ("text", () => app.Title = "a much longer title that wraps over more than one line of the box"),
            ("shorter text", () => app.Title = "x"),
            ("reorder keyed", () => app.Items = ["c", "a", "b"]),
            ("insert", () => app.Items = ["c", "d", "a", "b"]),
            ("remove", () => app.Items = ["d"]),
            ("padding", () => app.Padding = "3,1,3,1"),
            ("class", () => app.ListClass = "columns"),
            ("scroll", () => harness.Scroll.SetTop("small", 2, ScrollChangeSource.Parameter)),
            ("overlay on", () => app.Overlay = true),
            ("overlay moved", () => app.OverlayLeft = 7),
            ("overlay off", () => app.Overlay = false),
            ("table cell", () => app.Cell = "a wider cell"),
            ("figlet", () => app.Banner = "cd"),
            ("scrollbar appears", () => app.Lines = 8),
            ("scrolled under the bar", () => harness.Scroll.SetTop("lines", 3, ScrollChangeSource.Parameter)),
            ("scrolled again", () => harness.Scroll.SetTop("lines", 1, ScrollChangeSource.Parameter)),
            ("line edited under the bar", () => app.Line = "edited line that wraps at the width of this box"),
            ("title over unchanged lines", () => app.LinesHeader = "lines"),
            ("scrollbar goes", () => app.Lines = 2),
        ];

        foreach (var (name, change) in steps)
        {
            await renderer.Dispatcher.InvokeAsync(() =>
            {
                change();
                app.Refresh();
            });
            harness.AssertMatchesFullLayout(await renderer.RefreshSnapshotAsync(), name);
        }

        // A child component that renders on its own must make its ancestors in the parent's markup dirty.
        await renderer.Dispatcher.InvokeAsync(() => app.Child!.Set("changed by the child itself"));
        harness.AssertMatchesFullLayout(await renderer.RefreshSnapshotAsync(), "child component");
    }

    [Fact]
    public async Task UnchangedSubtree_KeepsItsSnapshotNodeAndWidget()
    {
        using var renderer = TestHelpers.CreateTestRenderer();
        var app = new App();
        var first = await renderer.MountComponentAsync(app, ParameterView.Empty, CancellationToken.None);
        var firstRoot = ((VdomFrameSource)first.Source!);
        firstRoot.Paint();
        var widgets = firstRoot.CurrentLayout!.Root.Children.ToArray();

        await renderer.Dispatcher.InvokeAsync(() =>
        {
            app.Title = "changed";
            app.Refresh();
        });
        var second = await renderer.RefreshSnapshotAsync();
        var secondSource = (VdomFrameSource)second.Source!;
        secondSource.Paint();

        second.Root!.Children[0].ShouldNotBeSameAs(first.Root!.Children[0]);
        second.Root.Children[1].ShouldBeSameAs(first.Root.Children[1]);
        var next = secondSource.CurrentLayout!.Root.Children;
        next[0].ShouldBeSameAs(widgets[0]);
        next[1].ShouldBeSameAs(widgets[1]);
    }

    private static void Text(RenderTreeBuilder builder, int sequence, string content)
    {
        builder.OpenElement(sequence, "span");
        builder.AddAttribute(sequence + 1, "data-text", "true");
        builder.AddAttribute(sequence + 2, "data-content", content);
        builder.CloseElement();
    }

    private sealed class App : ComponentBase
    {
        public string Title { get; set; } = "title";

        public string[] Items { get; set; } = ["a", "b", "c"];

        public string Padding { get; set; } = "1,0,1,0";

        public string ListClass { get; set; } = "rows";

        public bool Overlay { get; set; }

        public string Cell { get; set; } = "cell";

        public string Banner { get; set; } = "ab";

        public int Lines { get; set; } = 2;

        public string Line { get; set; } = "line";

        public string LinesHeader { get; set; } = "";

        public int OverlayLeft { get; set; } = 2;

        public Child? Child { get; private set; }

        public void Refresh() => StateHasChanged();

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "class", "panel");
            builder.AddAttribute(2, "data-padding", Padding);
            Text(builder, 3, Title);
            builder.CloseElement();

            builder.OpenElement(10, "div");
            builder.AddAttribute(11, "class", ListClass);
            foreach (var item in Items)
            {
                builder.OpenElement(12, "div");
                builder.SetKey(item);
                Text(builder, 13, item);
                builder.CloseElement();
            }

            builder.CloseElement();

            builder.OpenElement(20, "div");
            builder.AddAttribute(21, "class", "box");
            builder.AddAttribute(22, "data-height", "3");
            builder.AddAttribute(23, "data-overflow", "scroll");
            builder.AddAttribute(24, "data-scroll-id", "small");
            for (var i = 0; i < 6; i++)
            {
                Text(builder, 25, $"line {i}");
            }

            builder.CloseElement();

            builder.OpenElement(30, "div");
            builder.OpenComponent<Child>(31);
            builder.AddComponentReferenceCapture(32, child => Child = (Child)child);
            builder.CloseComponent();
            builder.CloseElement();

            // Rows past the fixed height collapse to empty bounds; the absolute child among them still paints.
            builder.OpenElement(50, "div");
            builder.AddAttribute(51, "class", "box");
            builder.AddAttribute(52, "data-height", "2");
            for (var i = 0; i < 4; i++)
            {
                builder.OpenElement(53, "div");
                Text(builder, 54, $"clipped {i}");
                builder.OpenElement(57, "div");
                builder.AddAttribute(58, "position", "absolute");
                builder.AddAttribute(59, "left", 20 + (i * 3));
                builder.AddAttribute(60, "top", 0);
                Text(builder, 61, $"a{i}");
                builder.CloseElement();
                builder.CloseElement();
            }

            builder.CloseElement();

            builder.OpenElement(70, "table");
            builder.OpenElement(71, "tbody");
            builder.OpenElement(72, "tr");
            builder.OpenElement(73, "td");
            Text(builder, 74, Cell);
            builder.CloseElement();
            builder.CloseElement();
            builder.CloseElement();
            builder.CloseElement();

            builder.OpenElement(80, "div");
            builder.AddAttribute(81, "class", "figlet");
            builder.AddAttribute(82, "data-content", Banner);
            builder.CloseElement();

            builder.OpenElement(90, "div");
            builder.AddAttribute(91, "class", "box");
            builder.AddAttribute(92, "data-width", "24");
            builder.AddAttribute(93, "data-height", "5");
            builder.AddAttribute(94, "data-overflow", "scroll");
            builder.AddAttribute(95, "data-scroll-id", "lines");
            builder.AddAttribute(96, "data-scrollbar-visibility", "Auto");
            builder.AddAttribute(97, "data-header", LinesHeader);
            for (var i = 0; i < Lines; i++)
            {
                Text(builder, 98, i == 1 ? Line : $"a line number {i} here");
            }

            builder.CloseElement();

            if (Overlay)
            {
                builder.OpenElement(40, "div");
                builder.AddAttribute(41, "position", "absolute");
                builder.AddAttribute(42, "left", OverlayLeft);
                builder.AddAttribute(43, "top", 1);
                builder.AddAttribute(44, "z-index", 5);
                Text(builder, 45, "overlay");
                builder.CloseElement();
            }
        }
    }

    private sealed class Child : ComponentBase
    {
        private string _value = "child";

        public void Set(string value)
        {
            _value = value;
            StateHasChanged();
        }

        protected override void BuildRenderTree(RenderTreeBuilder builder) => Text(builder, 0, _value);
    }
}
