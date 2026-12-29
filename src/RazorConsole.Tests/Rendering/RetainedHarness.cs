// Copyright (c) RazorConsole. All rights reserved.

#pragma warning disable BL0006

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RazorConsole.Core;
using RazorConsole.Core.Layout;
using RazorConsole.Core.Rendering;
using RazorConsole.Core.Vdom;

namespace RazorConsole.Tests.Rendering;

/// <summary>A renderer of a fixed size whose frames can be compared with a layout made from scratch.</summary>
internal sealed class RetainedHarness : IDisposable
{
    private readonly int _width;
    private readonly int _height;

    public RetainedHarness(int width = 80, int height = 24)
    {
        _width = width;
        _height = height;
        var services = new ServiceCollection();
        services.AddRazorConsoleServices();
        var provider = services.BuildServiceProvider();
        Scroll = provider.GetRequiredService<ScrollStateRegistry>();
        Layouts = provider.GetRequiredService<VNodeLayoutAccessor>();
        Renderer = new ConsoleRenderer(
            provider,
            NullLoggerFactory.Instance,
            provider.GetRequiredService<WidgetTranslationContext>(),
            provider.GetRequiredService<LayoutEngine>(),
            provider.GetRequiredService<VNodeIdAccessor>(),
            Layouts,
            new TerminalMonitor(width, height),
            Scroll);
    }

    public ConsoleRenderer Renderer { get; }

    public ScrollStateRegistry Scroll { get; }

    public VNodeLayoutAccessor Layouts { get; }

    public async Task<ConsoleRenderer.RenderSnapshot> MountAsync(IComponent component)
        => await Renderer.MountComponentAsync(component, ParameterView.Empty, CancellationToken.None);

    public async Task<ConsoleRenderer.RenderSnapshot> RefreshAsync(Fragment component)
    {
        await Renderer.Dispatcher.InvokeAsync(component.Refresh);
        return await Renderer.RefreshSnapshotAsync();
    }

    /// <summary>Paints the snapshot and checks its cells and the place of every node against a full layout.</summary>
    public void AssertMatchesFullLayout(ConsoleRenderer.RenderSnapshot snapshot, string step)
    {
        var actual = snapshot.Source!.Paint();
        var layout = new LayoutEngine().Layout(
            new WidgetTranslationContext(null, null, Scroll).Translate(snapshot.Root!),
            new BoxConstraints(0, _width, 0, _height));

        Cells(actual).ShouldBe(Cells(layout.ToFrameSource().Paint()), step);
        foreach (var expected in layout.EnumerateLayoutInfos())
        {
            Layouts.TryGetLayoutByVNodeId(expected.VNodeId, out var info).ShouldBeTrue(step);
            info.ShouldBe(expected, step);
        }
    }

    public static string Cells(TerminalCanvas canvas)
    {
        var lines = new List<string>();
        for (var y = 0; y < canvas.Height; y++)
        {
            var cells = Enumerable.Range(0, canvas.Width).Select(x => canvas[x, y]).ToArray();
            var styles = cells.Where(cell => !cell.CellStyle.IsPlain).Select(cell => cell.CellStyle.ToString());
            lines.Add(string.Concat(cells.Select(cell => cell.Text)) + string.Concat(styles));
        }

        return string.Join('\n', lines);
    }

    public static VNode Find(VNode node, string tag)
        => TryFind(node, tag) ?? throw new InvalidOperationException($"No <{tag}>.");

    private static VNode? TryFind(VNode node, string tag)
        => node.TagName == tag ? node : node.Children.Select(child => TryFind(child, tag)).FirstOrDefault(found => found is not null);

    public static void Text(RenderTreeBuilder builder, int sequence, string content)
    {
        builder.OpenElement(sequence, "span");
        builder.AddAttribute(sequence + 1, "data-text", "true");
        builder.AddAttribute(sequence + 2, "data-content", content);
        builder.CloseElement();
    }

    public static void Rows(RenderTreeBuilder builder, int sequence, int count, string content)
    {
        builder.OpenElement(sequence, "div");
        builder.AddAttribute(sequence + 1, "class", "rows");
        for (var i = 0; i < count; i++)
        {
            Text(builder, sequence + 2, content);
        }

        builder.CloseElement();
    }

    public static void Table(RenderTreeBuilder builder, int sequence, params string[] cells)
    {
        builder.OpenElement(sequence, "table");
        builder.OpenElement(sequence + 1, "tbody");
        builder.OpenElement(sequence + 2, "tr");
        foreach (var cell in cells)
        {
            builder.OpenElement(sequence + 3, "td");
            Text(builder, sequence + 4, cell);
            builder.CloseElement();
        }

        builder.CloseElement();
        builder.CloseElement();
        builder.CloseElement();
    }

    public static void OpenScrollBox(RenderTreeBuilder builder, int sequence, string scrollId, int height)
    {
        builder.OpenElement(sequence, "div");
        builder.AddAttribute(sequence + 1, "class", "box");
        builder.AddAttribute(sequence + 2, "data-overflow", "scroll");
        builder.AddAttribute(sequence + 3, "data-height", height);
        builder.AddAttribute(sequence + 4, "data-scroll-id", scrollId);
    }

    public void Dispose() => Renderer.Dispose();

    internal sealed class Fragment(Action<RenderTreeBuilder> build) : ComponentBase
    {
        public void Refresh() => StateHasChanged();

        protected override void BuildRenderTree(RenderTreeBuilder builder) => build(builder);
    }
}
