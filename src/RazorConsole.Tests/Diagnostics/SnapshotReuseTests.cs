// Copyright (c) RazorConsole. All rights reserved.

using Microsoft.AspNetCore.Components;
using RazorConsole.Core.Layout;

namespace RazorConsole.Tests.Diagnostics;

public sealed class SnapshotReuseTests
{
    [Fact]
    public async Task RefreshSnapshot_WithNothingChanged_ReturnsTheSameSnapshot()
    {
        var ct = TestContext.Current.CancellationToken;
        using var renderer = DiagnosticsHooksTests.CreateRenderer();
        var mounted = await renderer.MountComponentAsync<TextComponent>(ParameterView.Empty, ct);

        var first = renderer.RefreshSnapshot();
        var second = renderer.RefreshSnapshot();

        first.Sequence.ShouldBe(mounted.Sequence);
        second.Sequence.ShouldBe(first.Sequence);
        second.Source.ShouldBeSameAs(first.Source);
    }

    [Fact]
    public async Task ScrollStateChanges_KeepTheSnapshot_AndItsSourceLaysTheTreeOutAgain()
    {
        var ct = TestContext.Current.CancellationToken;
        using var renderer = DiagnosticsHooksTests.CreateRenderer();
        var mounted = await renderer.MountComponentAsync<TextComponent>(ParameterView.Empty, ct);
        var registry = renderer.ScrollRegistry.ShouldNotBeNull();
        var source = mounted.Source.ShouldNotBeNull();
        source.Paint();
        var layouts = renderer.Layouter.LayoutCount;

        // A repaint with nothing changed paints the layout it has.
        source.Paint();
        renderer.Layouter.LayoutCount.ShouldBe(layouts);

        registry.SetTop("a", 2, ScrollChangeSource.Parameter);
        renderer.RefreshSnapshot().Sequence.ShouldBe(mounted.Sequence);
        source.Paint();
        renderer.Layouter.LayoutCount.ShouldBe(layouts + 1);

        registry.SetSticky("a", true);
        source.Paint();
        renderer.Layouter.LayoutCount.ShouldBe(layouts + 2);

        registry.Remove("a");
        source.Paint();
        renderer.Layouter.LayoutCount.ShouldBe(layouts + 3);
    }

    [Fact]
    public async Task RefreshSnapshot_AfterAnUnchangedOffsetIsSetAgain_KeepsTheSnapshot()
    {
        var ct = TestContext.Current.CancellationToken;
        using var renderer = DiagnosticsHooksTests.CreateRenderer();
        await renderer.MountComponentAsync<TextComponent>(ParameterView.Empty, ct);
        var registry = renderer.ScrollRegistry.ShouldNotBeNull();
        registry.SetTop("a", 2, ScrollChangeSource.Parameter);
        var first = renderer.RefreshSnapshot();

        registry.SetTop("a", 2, ScrollChangeSource.Parameter);
        registry.ReportLayout("a", 10, 4);
        var again = renderer.RefreshSnapshot();

        again.Sequence.ShouldBe(first.Sequence);
        again.Source.ShouldBeSameAs(first.Source);
    }

    private sealed class TextComponent : ComponentBase
    {
        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "div");
            builder.AddContent(1, "hello");
            builder.CloseElement();
        }
    }
}
