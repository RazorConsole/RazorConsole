// Copyright (c) RazorConsole. All rights reserved.

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RazorConsole.Core;
using RazorConsole.Core.Input;
using RazorConsole.Core.Layout;
using RazorConsole.Core.Rendering;
using RazorConsole.Tests.Integration.Fixtures;

namespace RazorConsole.Tests.Rendering;

public sealed class PresentTimeLayoutTests
{
    [Fact]
    public async Task ARenderStorm_IsLaidOutOncePerPresentedFrame_NotOncePerRender()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var terminal = new SlowTerminal(new TerminalSize(40, 5), presentTime: TimeSpan.FromMilliseconds(20));
        var builder = Host.CreateApplicationBuilder();
        builder.UseRazorConsole<RenderStorm>(app =>
        {
            app.Services.AddSingleton<ITerminal>(terminal);
            app.Services.Configure<ConsoleAppOptions>(options => options.Diagnostics = RazorConsoleDiagnostics.Disabled);
        });
        using var host = builder.Build();
        var renderer = host.Services.GetRequiredService<ConsoleRenderer>();

        await host.StartAsync(cancellationToken);
        await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        RenderStorm.Stop = true;
        await host.StopAsync(cancellationToken);

        var renders = RenderStorm.Renders;
        var frames = terminal.Frames;
        var layouts = renderer.Layouter.LayoutCount;
        TestContext.Current.TestOutputHelper?.WriteLine($"renders {renders}, frames {frames}, layouts {layouts}");

        // The terminal takes 20 ms per frame, so renders are merged into a later frame before they are painted.
        renders.ShouldBeGreaterThan(frames, $"renders {renders}, frames {frames}");

        // A merged render is never laid out. A frame being painted while the app shuts down can be laid out and not
        // presented.
        layouts.ShouldBeLessThanOrEqualTo(frames + 1, $"layouts {layouts}, frames {frames}, renders {renders}");
        layouts.ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task ScrollIntoView_OfARenderNotOnScreenYet_ScrollsOnceItIsLaidOut()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var services = new ServiceCollection();
        services.AddSingleton(new TerminalMonitor(30, 8));
        services.AddRazorConsoleServices();
        await using var provider = services.BuildServiceProvider();
        var renderer = provider.GetRequiredService<ConsoleRenderer>();
        var navigator = provider.GetRequiredService<ScrollInputNavigator>();
        var controller = new ScrollController();
        var snapshot = await renderer.MountComponentAsync<ScrollControllerHost>(
            ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(ScrollControllerHost.Controller)] = controller,
                [nameof(ScrollControllerHost.Grow)] = new ScrollControllerHost.GrowHandle(),
            }),
            cancellationToken);

        // Rendered but not painted, so not laid out: there is nothing to scroll by yet.
        (await navigator.ScrollIntoViewAsync("target")).ShouldBeTrue();
        controller.Metrics.Top.ShouldBe(0);

        snapshot.Source.ShouldNotBeNull().Paint();

        var scrolled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        controller.MetricsChanged += metrics =>
        {
            if (metrics.Top > 0)
            {
                scrolled.TrySetResult();
            }
        };

        if (controller.Metrics.Top == 0)
        {
            await scrolled.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        }

        controller.Metrics.Top.ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task ReadingTheLayout_OfATreeANewerRenderReplaced_DoesNotLayItOutAgain()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var monitor = new TerminalMonitor(30, 8);
        var services = new ServiceCollection();
        services.AddSingleton(monitor);
        services.AddRazorConsoleServices();
        await using var provider = services.BuildServiceProvider();
        var renderer = provider.GetRequiredService<ConsoleRenderer>();
        var snapshot = await renderer.MountComponentAsync<ScrollControllerHost>(
            ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(ScrollControllerHost.Controller)] = new ScrollController(),
                [nameof(ScrollControllerHost.Grow)] = new ScrollControllerHost.GrowHandle(),
            }),
            cancellationToken);
        var root = snapshot.Root.ShouldNotBeNull();
        var shown = new VdomFrameSource(root, renderSequence: 1, renderer.Layouter);
        var mergedAway = new VdomFrameSource(root, renderSequence: 2, renderer.Layouter);
        var newest = new VdomFrameSource(root, renderSequence: 3, renderer.Layouter);
        shown.Paint();
        var shownLayouts = shown.Layouts;
        newest.Paint();
        monitor.Resize(40, 8);
        var layouts = renderer.Layouter.LayoutCount;

        // Laying the old trees out would write their scroll metrics over the newest tree's.
        shown.Layouts.ShouldBeSameAs(shownLayouts);
        mergedAway.Layouts.ShouldBeNull();
        renderer.Layouter.LayoutCount.ShouldBe(layouts);

        newest.Layouts.ShouldNotBeNull();
        renderer.Layouter.LayoutCount.ShouldBe(layouts + 1);
    }

    // Renders again as soon as it rendered, as an animation that runs flat out does.
    public sealed class RenderStorm : ComponentBase
    {
        private static int s_renders;

        public static volatile bool Stop;

        public static int Renders => Volatile.Read(ref s_renders);

        protected override void OnInitialized()
        {
            Stop = false;
            Volatile.Write(ref s_renders, 0);
        }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            var count = Interlocked.Increment(ref s_renders);
            builder.OpenElement(0, "div");
            builder.AddContent(1, $"render {count}");
            builder.CloseElement();
        }

        protected override void OnAfterRender(bool firstRender)
        {
            // From the thread pool: an idle dispatcher runs InvokeAsync inline, which would recurse.
            if (!Stop)
            {
                _ = Task.Run(() => InvokeAsync(StateHasChanged));
            }
        }
    }

    private sealed class SlowTerminal(TerminalSize size, TimeSpan presentTime) : ITerminal
    {
        private int _frames;

        public int Frames => Volatile.Read(ref _frames);

        public TerminalSize Size => size;

        public event Action<TerminalSize>? Resized
        {
            add { }
            remove { }
        }

        public bool KeepsLastFrameAfterDispose => true;

        public ITerminalInput Input => ITerminalInput.None;

        public ITerminalActions Actions { get; } = Substitute.For<ITerminalActions>();

        public async ValueTask PresentAsync(TerminalFrame frame, CancellationToken cancellationToken = default)
        {
            await Task.Delay(presentTime, cancellationToken);
            Interlocked.Increment(ref _frames);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
