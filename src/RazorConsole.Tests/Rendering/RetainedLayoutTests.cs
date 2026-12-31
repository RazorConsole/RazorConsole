// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Core.Layout;
using RazorConsole.Core.Utilities;
using Spectre.Console;
using static RazorConsole.Tests.Rendering.RetainedHarness;

namespace RazorConsole.Tests.Rendering;

/// <summary>What must hold although widgets are kept between layouts and lookups are built when they are read.</summary>
public sealed class RetainedLayoutTests
{
    [Fact]
    public async Task RandomChanges_MatchAFullLayout()
    {
        for (var seed = 1; seed <= 20; seed++)
        {
            using var harness = new RetainedHarness(30, 20);
            var random = new Random(seed);
            var (above, side, first, second, tableFirst, lines) = (1, 3, "cell", "other", true, 4);
            var component = new Fragment(builder =>
            {
                builder.OpenElement(0, "div");
                builder.AddAttribute(1, "class", "rows");
                Rows(builder, 10, above, "above");
                builder.OpenElement(20, "div");
                builder.AddAttribute(21, "class", "columns");
                if (tableFirst)
                {
                    Table(builder, 30, first, second);
                }

                Rows(builder, 40, side, "sidebar123");
                if (!tableFirst)
                {
                    Table(builder, 50, first);
                }

                builder.CloseElement();
                OpenScrollBox(builder, 60, "lines", 4);
                for (var i = 0; i < lines; i++)
                {
                    Text(builder, 70, $"line {i}");
                }

                builder.CloseElement();
                builder.CloseElement();
            });

            harness.AssertMatchesFullLayout(await harness.MountAsync(component), $"seed {seed}, mount");
            for (var step = 0; step < 25; step++)
            {
                switch (random.Next(7))
                {
                    case 0:
                        above = random.Next(0, 24);
                        break;
                    case 1:
                        side = random.Next(0, 20);
                        break;
                    case 2:
                        first = new string('x', random.Next(1, 120));
                        break;
                    case 3:
                        second = string.Join(' ', Enumerable.Repeat("word", random.Next(1, 20)));
                        break;
                    case 4:
                        tableFirst = !tableFirst;
                        break;
                    case 5:
                        lines = random.Next(0, 12);
                        break;
                    default:
                        harness.Scroll.SetTop("lines", random.Next(0, 9), ScrollChangeSource.Parameter);
                        break;
                }

                harness.AssertMatchesFullLayout(await harness.RefreshAsync(component), $"seed {seed}, step {step}");
            }
        }
    }

    [Fact]
    public async Task ATableWithoutRoom_HasNoPlaceForItsCells()
    {
        using var harness = new RetainedHarness(40, 10);
        var above = 1;
        var component = new Fragment(builder =>
        {
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "class", "rows");
            Rows(builder, 2, above, "row");
            Table(builder, 10, "cell");
            builder.CloseElement();
        });
        var snapshot = await harness.MountAsync(component);
        snapshot.Source!.Paint();

        above = 10;
        snapshot = await harness.RefreshAsync(component);
        snapshot.Source!.Paint();

        harness.Layouts.TryGetLayoutByVNodeId(Find(snapshot.Root!, "td").ID, out var cell).ShouldBeTrue();
        cell.VisibleBounds!.Value.IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public async Task CanvasPixelsChangedInPlace_ArePaintedByTheNextRender()
    {
        using var harness = new RetainedHarness();
        var pixels = new (int, int, Color)[] { (0, 0, Color.Red) };
        var tick = 0;
        var component = new Fragment(builder =>
        {
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "class", "rows");
            Text(builder, 2, $"tick {tick}");
            builder.OpenComponent<RazorConsole.Components.SpectreCanvas>(5);
            builder.AddAttribute(6, "Pixels", pixels);
            builder.AddAttribute(7, "CanvasWidth", 2);
            builder.AddAttribute(8, "CanvasHeight", 2);
            builder.CloseComponent();
            builder.CloseElement();
        });
        harness.AssertMatchesFullLayout(await harness.MountAsync(component), "mount");

        pixels[0] = (0, 0, Color.Blue);
        tick++;
        harness.AssertMatchesFullLayout(await harness.RefreshAsync(component), "pixels");
    }

    [Fact]
    public async Task AFigletFontRegisteredLater_IsUsedByTheNextRender()
    {
        using var harness = new RetainedHarness();
        var font = $"font-{Guid.NewGuid()}";
        var tick = 0;
        var component = new Fragment(builder =>
        {
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "class", "rows");
            Text(builder, 2, $"tick {tick}");
            builder.OpenElement(5, "div");
            builder.AddAttribute(6, "class", "figlet");
            builder.AddAttribute(7, "data-content", "a");
            builder.AddAttribute(8, "data-font", font);
            builder.CloseElement();
            builder.CloseElement();
        });
        var before = ((RazorConsole.Core.Rendering.VdomFrameSource)(await harness.MountAsync(component)).Source!);
        before.Paint();
        var fallback = before.CurrentLayout!.Root.Children[1];

        FigletFontRegistry.Add(font, FigletFont.Default);
        tick++;
        var after = (RazorConsole.Core.Rendering.VdomFrameSource)(await harness.RefreshAsync(component)).Source!;
        after.Paint();

        after.CurrentLayout!.Root.Children[1].ShouldNotBeSameAs(fallback);
    }

    [Fact]
    public async Task AReplacedEmptyChildOfAScrollBox_HasItsOwnLayout()
    {
        using var harness = new RetainedHarness();
        var key = "a";
        var component = new Fragment(builder =>
        {
            OpenScrollBox(builder, 0, "box", 4);
            builder.OpenElement(10, "section");
            builder.SetKey(key);
            builder.CloseElement();
            builder.CloseElement();
        });
        harness.AssertMatchesFullLayout(await harness.MountAsync(component), "mount");

        key = "b";
        harness.AssertMatchesFullLayout(await harness.RefreshAsync(component), "replaced");
    }

    [Fact]
    public async Task AFrameThatWasNotReadInTime_StillHasItsLayout()
    {
        using var harness = new RetainedHarness();
        var above = 1;
        var component = new Fragment(builder =>
        {
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "class", "rows");
            Rows(builder, 2, above, "row");
            builder.OpenElement(10, "section");
            Text(builder, 11, "target");
            builder.CloseElement();
            builder.CloseElement();
        });
        var first = await harness.MountAsync(component);
        first.Source!.Paint();
        above = 5;
        (await harness.RefreshAsync(component)).Source!.Paint();

        var id = Find(first.Root!, "section").ID;
        first.Source.Layouts!.Single(layout => layout.VNodeId == id).Top.ShouldBe(1);
        harness.Layouts.GetLayoutByVNodeIdOrDefault(id)!.Value.Top.ShouldBe(5);
    }

    [Fact]
    public async Task PaintingAnOlderFrame_LeavesTheScrollStateAlone()
    {
        using var harness = new RetainedHarness();
        var lines = 50;
        var component = new Fragment(builder =>
        {
            OpenScrollBox(builder, 0, "log", 10);
            for (var i = 0; i < lines; i++)
            {
                Text(builder, 10, $"line {i}");
            }

            builder.CloseElement();
        });
        harness.Scroll.SetSticky("log", true);
        var old = await harness.MountAsync(component);
        var shown = Cells(old.Source!.Paint());
        lines = 100;
        var current = await harness.RefreshAsync(component);
        var newest = Cells(current.Source!.Paint());
        var state = harness.Scroll.Get("log");
        state.Top.ShouldBe(90);

        Cells(old.Source.Paint()).ShouldBe(shown);

        harness.Scroll.Get("log").ShouldBe(state);
        Cells(current.Source.Paint()).ShouldBe(newest);
    }

    [Fact]
    public async Task ALookupThatWaitsForALayout_ReadsTheNewOne()
    {
        using var harness = new RetainedHarness();
        var text = "a";
        var component = new Fragment(builder => Text(builder, 0, text));
        (await harness.MountAsync(component)).Source!.Paint();
        text = "wider";
        var snapshot = await harness.RefreshAsync(component);
        int? width = null;
        var reader = new Thread(() => width = harness.Layouts.GetLayoutByVNodeIdOrDefault(snapshot.Root!.ID)?.Width);

        lock (harness.Renderer.Layouter.WidgetLock)
        {
            reader.Start();
            SpinWait.SpinUntil(() => reader.ThreadState.HasFlag(ThreadState.WaitSleepJoin), TimeSpan.FromSeconds(5)).ShouldBeTrue();
            harness.Renderer.Layouter.Layout(snapshot.Root!, snapshot.Sequence);
        }

        reader.Join(TimeSpan.FromSeconds(10)).ShouldBeTrue();
        width.ShouldBe(5);
    }

    [Fact]
    public async Task ALayoutThatFails_KeepsTheLayoutOnScreen()
    {
        using var harness = new RetainedHarness();
        var above = 1;
        var component = new Fragment(builder =>
        {
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "class", "rows");
            Rows(builder, 2, above, "row");
            builder.OpenElement(10, "section");
            Text(builder, 11, "target");
            builder.CloseElement();
            OpenScrollBox(builder, 20, "box", 3);
            for (var i = 0; i < 5 + above; i++)
            {
                Text(builder, 30, "line");
            }

            builder.CloseElement();
            builder.CloseElement();
        });
        var first = await harness.MountAsync(component);
        first.Source!.Paint();
        above = 4;
        var second = await harness.RefreshAsync(component);
        Action<string, ScrollMetrics> fail = (_, _) => throw new InvalidOperationException("layout failed");
        harness.Scroll.MetricsChanged += fail;

        Should.Throw<InvalidOperationException>(() => second.Source!.Paint());

        harness.Layouts.GetLayoutByVNodeIdOrDefault(Find(first.Root!, "section").ID)!.Value.Top.ShouldBe(1);

        harness.Scroll.MetricsChanged -= fail;
        harness.AssertMatchesFullLayout(second, "after the failure");
    }
}
