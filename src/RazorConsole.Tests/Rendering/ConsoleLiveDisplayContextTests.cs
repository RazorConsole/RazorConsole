// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Core.Rendering;
using RazorConsole.Core.Rendering.ComponentMarkup;
using RazorConsole.Core.Vdom;
using Spectre.Console;

namespace RazorConsole.Tests.Rendering;

public sealed class ConsoleLiveDisplayContextTests
{
    [Fact]
    public void AnEarlierRender_NeverReplacesALaterOne()
    {
        var canvas = new RecordingCanvas();
        var later = Snapshot("later", 5);
        using var context = ConsoleLiveDisplayContext.CreateForTesting(canvas);

        context.Present(later);
        context.Present(Snapshot("earlier", 3));
        context.UpdateView(Snapshot("also earlier", 4));

        canvas.Targets.ShouldBe([later.Source]);
    }

    [Fact]
    public void Present_ShowsASnapshotWhoseTreeDidNotChange()
    {
        var canvas = new RecordingCanvas();
        var first = Snapshot("same", 1, treeVersion: 1);
        var second = Snapshot("same", 2, treeVersion: 1);
        using var context = ConsoleLiveDisplayContext.CreateForTesting(canvas);

        context.UpdateView(first).ShouldBeTrue();
        context.UpdateView(second).ShouldBeFalse();
        context.Present(second);

        canvas.Targets.ShouldBe([first.Source, second.Source]);
    }

    [Fact]
    public void UpdateView_RepaintsWhenTheTreeVersionChanges()
    {
        var canvas = new RecordingCanvas();
        using var context = ConsoleLiveDisplayContext.CreateForTesting(canvas);

        context.UpdateView(Snapshot("same", 1, treeVersion: 1)).ShouldBeTrue();
        context.UpdateView(Snapshot("same", 2, treeVersion: 2)).ShouldBeTrue();
    }

    [Fact]
    public async Task ARenderWithoutEdits_KeepsTheTreeVersion()
    {
        using var renderer = TestHelpers.CreateTestRenderer();
        var component = new StaticComponent();
        var first = await renderer.MountComponentAsync(component, Microsoft.AspNetCore.Components.ParameterView.Empty, CancellationToken.None);

        await renderer.Dispatcher.InvokeAsync(component.Refresh);
        var second = await renderer.RefreshSnapshotAsync();

        first.TreeVersion.ShouldBeGreaterThan(0);
        second.TreeVersion.ShouldBe(first.TreeVersion);
    }

    private static ConsoleRenderer.RenderSnapshot Snapshot(string text, long sequence, long treeVersion = 0)
    {
        var root = VNode.CreateElement("div");
        root.AddChild(VNode.CreateText(text));
        return new ConsoleRenderer.RenderSnapshot(root, TestFrames.Of(new Text(text), sequence), Array.Empty<IAnimatedConsoleRenderable>())
        {
            Sequence = sequence,
            TreeVersion = treeVersion,
        };
    }

    private sealed class StaticComponent : Microsoft.AspNetCore.Components.ComponentBase
    {
        public void Refresh() => StateHasChanged();

        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
            => builder.AddContent(0, "static");
    }

    private sealed class RecordingCanvas : ConsoleLiveDisplayContext.ILiveDisplayCanvas
    {
        public List<FrameSource?> Targets { get; } = [];

        public event Action? Refreshed;

        public void UpdateTarget(FrameSource? source) => Targets.Add(source);

        public void Refresh() => Refreshed?.Invoke();

        public Task WhenIdleAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
