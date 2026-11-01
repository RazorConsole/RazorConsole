// Copyright (c) RazorConsole. All rights reserved.

#pragma warning disable BL0006 // RenderTree types are "internal-ish"; acceptable for console renderer tests.
using System.Collections.Concurrent;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using RazorConsole.Core;
using RazorConsole.Core.Controllers;
using RazorConsole.Core.Input;
using RazorConsole.Core.Rendering;
using RazorConsole.Core.Vdom;
using RazorConsole.Tests.TestComponents;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace RazorConsole.Tests.Rendering;

public sealed class ConsoleRendererTests
{
    [Fact]
    public async Task ElementCapturesComponentChildren_AsRenderableNodes()
    {
        using var renderer = TestHelpers.CreateTestRenderer();

        var snapshot = await renderer.MountComponentAsync<ContainerComponent>(ParameterView.Empty, CancellationToken.None);

        var root = snapshot.Root.ShouldBeOfType<Core.Vdom.VNode>();
        root.Kind.ShouldBe(Core.Vdom.VNodeKind.Element);
        root.TagName.ShouldBe("div");
        Enumerate(root).Skip(1).ShouldNotContain(node => node.Kind == Core.Vdom.VNodeKind.Component);

        root.Children.ShouldHaveSingleItem();
        var span = root.Children.Single();
        span.Kind.ShouldBe(Core.Vdom.VNodeKind.Element);
        span.TagName.ShouldBe("span");
        span.Children.ShouldHaveSingleItem();
        var text = span.Children.Single();
        text.Kind.ShouldBe(Core.Vdom.VNodeKind.Text);
        text.Text.ShouldBe("child");
    }

    [Fact]
    public async Task MountComponentAsync_WithValidComponent_ReturnsSnapshot()
    {
        using var renderer = TestHelpers.CreateTestRenderer();

        var snapshot = await renderer.MountComponentAsync<SimpleComponent>(ParameterView.Empty, CancellationToken.None);

        snapshot.Root.ShouldNotBeNull();
        snapshot.Source.ShouldNotBeNull();
    }

#if NET9_0_OR_GREATER
    [Fact]
    public async Task RendererInfo_IsAnInteractiveConsoleRenderer()
    {
        using var renderer = TestHelpers.CreateTestRenderer();

        var snapshot = await renderer.MountComponentAsync<RendererInfoComponent>(ParameterView.Empty, CancellationToken.None);

        var root = snapshot.Root.ShouldBeOfType<VNode>();
        root.Children.Single().Text.ShouldBe("Console interactive=True");
    }
#endif

    [Fact]
    public async Task WidgetLayoutPipeline_WithSimpleComponent_ReturnsCanvasRenderableOutput()
    {
        using var renderer = CreateWidgetLayoutRenderer(out _);

        var snapshot = await renderer.MountComponentAsync<SimpleComponent>(ParameterView.Empty, CancellationToken.None);

        snapshot.Root.ShouldNotBeNull();
        snapshot.Source.ShouldNotBeNull();
        RenderToText(snapshot.Source!.Paint().ToRenderable(), maxWidth: 20).ShouldBe("Simple");
    }

    [Fact]
    public async Task WidgetLayoutPipeline_CollectsAnimatedLeafRenderables()
    {
        using var renderer = CreateWidgetLayoutRenderer(out _);

        var snapshot = await renderer.MountComponentAsync<SpinnerComponent>(ParameterView.Empty, CancellationToken.None);

        snapshot.Source.ShouldNotBeNull();
        snapshot.AnimatedRenderables.Count.ShouldBe(1);
        RenderToText(snapshot.Source!.Paint().ToRenderable(), maxWidth: 20).ShouldContain("Loading");
    }

    [Fact]
    public async Task WidgetLayoutPipeline_PopulatesLayoutAccessorByHook()
    {
        using var renderer = CreateWidgetLayoutRenderer(out var serviceProvider);
        var layoutAccessor = serviceProvider.GetRequiredService<IVNodeLayoutAccessor>();

        await renderer.MountComponentAsync<HookedRowsComponent>(ParameterView.Empty, CancellationToken.None);

        layoutAccessor.TryGetLayoutByHookKey("root-hook", out var rootLayout).ShouldBeTrue();
        rootLayout.Top.ShouldBe(0);
        rootLayout.Left.ShouldBe(0);
        rootLayout.Width.ShouldBe(1);
        rootLayout.Height.ShouldBe(2);

        layoutAccessor.TryGetLayoutByHookKey("first-hook", out var firstLayout).ShouldBeTrue();
        firstLayout.Top.ShouldBe(0);
        firstLayout.Left.ShouldBe(0);
        firstLayout.Width.ShouldBe(1);
        firstLayout.Height.ShouldBe(1);

        layoutAccessor.TryGetLayoutByFocusKey("first-focus", out var focusedLayout).ShouldBeTrue();
        focusedLayout.VNodeId.ShouldBe(firstLayout.VNodeId);
        focusedLayout.Top.ShouldBe(firstLayout.Top);
        focusedLayout.Left.ShouldBe(firstLayout.Left);
        focusedLayout.Width.ShouldBe(firstLayout.Width);
        focusedLayout.Height.ShouldBe(firstLayout.Height);

        var ancestry = layoutAccessor.GetLayoutAncestorsByFocusKey("first-focus");
        ancestry.Count.ShouldBe(2);
        ancestry[0].VNodeId.ShouldBe(rootLayout.VNodeId);
        ancestry[1].VNodeId.ShouldBe(firstLayout.VNodeId);
    }

    [Fact]
    public async Task MountComponentAsync_WithCancellation_ThrowsOperationCanceledException()
    {
        using var renderer = TestHelpers.CreateTestRenderer();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(async () =>
            await renderer.MountComponentAsync<SimpleComponent>(ParameterView.Empty, cts.Token));
    }

    [Fact]
    public async Task MountComponentAsync_AfterDispose_ThrowsObjectDisposedException()
    {
        var renderer = TestHelpers.CreateTestRenderer();
        renderer.Dispose();

        await Should.ThrowAsync<ObjectDisposedException>(async () =>
            await renderer.MountComponentAsync<SimpleComponent>(ParameterView.Empty, CancellationToken.None));
    }

    [Fact]
    public async Task MountComponentAsync_WithParameters_PassesParametersToComponent()
    {
        using var renderer = TestHelpers.CreateTestRenderer();

        var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
        {
            { "Text", "Test" }
        });

        var snapshot = await renderer.MountComponentAsync<ParameterComponent>(parameters, CancellationToken.None);

        var root = snapshot.Root.ShouldBeOfType<Core.Vdom.VNode>();
        root.Kind.ShouldBe(Core.Vdom.VNodeKind.Element);
        root.TagName.ShouldBe("div");
        root.Children.ShouldHaveSingleItem();

        var text = root.Children.Single();
        text.Kind.ShouldBe(Core.Vdom.VNodeKind.Text);
        text.Text.ShouldBe("Test");
    }

    [Fact]
    public async Task UpdatesAttribute_InsideRegion_AppliesCorrectly()
    {
        // Arrange
        using var renderer = TestHelpers.CreateTestRenderer();
        var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
        {
            { "Value", "Start" }
        });

        // Act
        var snapshot = await renderer.MountComponentAsync<RegionTestComponent>(parameters, CancellationToken.None);

        var element = FindDiv(snapshot.Root!);
        element.ShouldNotBeNull().Attributes["data-val"].ShouldBe("Start");

        // Prepare for Update: catch the snapshot where value becomes "End"
        var tcs = new TaskCompletionSource<ConsoleRenderer.RenderSnapshot>();
        using var sub = renderer.Subscribe(new SimpleObserver(s =>
        {
            var el = FindDiv(s.Root);
            if (el != null && el.Attributes.TryGetValue("data-val", out var val) && val == "End")
            {
                tcs.TrySetResult(s);
            }
        }));

        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            // Update via captured instance
            await RegionTestComponent.Instance!.SetParametersAsync(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                { "Value", "End" }
            }));
        });

        // Assert
        var updatedSnapshot = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        var updatedElement = FindDiv(updatedSnapshot.Root!);
        updatedElement.ShouldNotBeNull().Attributes["data-val"].ShouldBe("End");
    }

    [Fact]
    public async Task RemovesAttribute_InsideRegion_AppliesCorrectly()
    {
        using var renderer = TestHelpers.CreateTestRenderer();
        var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
        {
            { "Value", "Start" }
        });

        var snapshot = await renderer.MountComponentAsync<RegionTestComponent>(parameters, CancellationToken.None);
        FindDiv(snapshot.Root!).ShouldNotBeNull().Attributes.ContainsKey("data-val").ShouldBeTrue();

        var tcs = new TaskCompletionSource<ConsoleRenderer.RenderSnapshot>();
        using var sub = renderer.Subscribe(new SimpleObserver(s =>
        {
            var el = FindDiv(s.Root);
            if (el != null && !el.Attributes.ContainsKey("data-val"))
            {
                tcs.TrySetResult(s);
            }
        }));

        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            await RegionTestComponent.Instance!.SetParametersAsync(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                { "Value", "Start" },
                { "HasAttribute", false }
            }));
        });

        await tcs.Task.WaitAsync(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ReorderingKeyedChildren_MovesThem()
    {
        using var renderer = TestHelpers.CreateTestRenderer();
        var snapshot = await renderer.MountComponentAsync<KeyedListComponent>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { { "Items", new[] { "a", "b", "c" } } }),
            CancellationToken.None);
        Texts(snapshot.Root!).ShouldBe(["a", "b", "c"]);

        var tcs = new TaskCompletionSource<ConsoleRenderer.RenderSnapshot>();
        using var sub = renderer.Subscribe(new SimpleObserver(s =>
        {
            if (s.Root is { } root && Texts(root)[0] != "a")
            {
                tcs.TrySetResult(s);
            }
        }));
        await renderer.Dispatcher.InvokeAsync(() => KeyedListComponent.Instance!.SetParametersAsync(
            ParameterView.FromDictionary(new Dictionary<string, object?> { { "Items", new[] { "c", "a", "b" } } })));

        var updated = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        Texts(updated.Root!).ShouldBe(["c", "a", "b"]);

        static string[] Texts(VNode root) => [.. root.Children.Select(c => c.Children.Single().Text)];
    }

    [Fact]
    public async Task NestedComponentRenderingTestAsync()
    {
        // Arrange
        using var renderer = TestHelpers.CreateTestRenderer();
        var component = new NestedComponent();
        await renderer.MountComponentAsync(component, ParameterView.Empty, CancellationToken.None);

        // Act
        var tcs = new TaskCompletionSource<ConsoleRenderer.RenderSnapshot>();
        using var sub = renderer.Subscribe(new SimpleObserver(s =>
        {
            var rootNode = s.Root;
            if (rootNode is not null &&
                rootNode.Children.Count() > 0 &&
                rootNode.Children[0].Children[0].Text.Contains("Component is ready."))
            {
                tcs.TrySetResult(s);
            }
        }));

        await renderer.Dispatcher.InvokeAsync(() =>
        {
            component.UpdateOffset(10);
            component.Ready();
        });

        // Assert
        var updatedSnapshot = await tcs.Task.WaitAsync(TestContext.Current.CancellationToken);
        var root = updatedSnapshot.Root.ShouldNotBeNull();
        root.Children.Count().ShouldBe(2);
        foreach (var child in root.Children[0].Children)
        {
            // child might be Text
            if (child.Kind != VNodeKind.Element)
            {
                continue;
            }
            child.Children.Count().ShouldBe(2);
            child.Children[0].Text.ShouldBe("10");
            child.Children[1].Text.ShouldBe("10");
        }
    }

    [Fact]
    public async Task ObserverNotifications_CoalesceWhilePreviousNotificationIsRunning()
    {
        using var renderer = TestHelpers.CreateTestRenderer();
        var component = new BurstRenderComponent();
        await renderer.MountComponentAsync(component, ParameterView.Empty, CancellationToken.None);

        var observer = new BlockingObserver();
        using var subscription = renderer.Subscribe(observer);

        await component.SetValueAsync(1);
        await observer.WaitUntilBlockedAsync(TestContext.Current.CancellationToken);

        for (var i = 2; i <= 50; i++)
        {
            await component.SetValueAsync(i);
        }

        observer.Release();
        await observer.WaitForValueAsync(50, TestContext.Current.CancellationToken);

        // The mount snapshot (0) can arrive twice: Subscribe replays it, and its own notification may still be queued.
        observer.Values.Count(v => v != 0).ShouldBeLessThanOrEqualTo(2);
        observer.Values.ShouldContain(50);
    }

    [Fact]
    public async Task Dispatcher_ConcurrentStateUpdates_SerializesRenderTreeDiffs()
    {
        using var renderer = TestHelpers.CreateTestRenderer();
        var component = new BurstRenderComponent();
        await renderer.MountComponentAsync(component, ParameterView.Empty, CancellationToken.None);

        await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => component.IncrementAsync()));

        var snapshot = renderer.RefreshSnapshot();
        ReadText(snapshot.Root).ShouldBe("100");
    }

    [Fact]
    public async Task MountComponentAsync_RenderAfterTheFirst_ReturnsTheNewest()
    {
        using var renderer = TestHelpers.CreateTestRenderer();

        var mounted = await renderer.MountComponentAsync(new RenderTwiceWhileMountingComponent(), ParameterView.Empty, TestContext.Current.CancellationToken);

        ConsoleViewResult.FromSnapshot(mounted).Html.ShouldContain("loaded");
    }

    [Fact]
    public async Task EventDispatchedFromOnAfterRender_DoesNotReapplyTheRenderBatch()
    {
        using var renderer = TestHelpers.CreateTestRenderer();
        var component = new FocusAfterRenderComponent();
        var mounted = await renderer.MountComponentAsync(component, ParameterView.Empty, CancellationToken.None);
        var onFocus = mounted.Root.ShouldNotBeNull().Events.Single(e => e.Name == "onfocus").HandlerId;

        // As FocusManager.FocusAsync does from OnAfterRenderAsync: the event is raised while the batch that inserted the span is still in progress.
        var dispatcher = new RendererKeyboardEventDispatcher(renderer);
        component.AfterShow = () => dispatcher.DispatchAsync(_ => onFocus, new FocusEventArgs { Type = "focus" }, CancellationToken.None);
        await component.ShowAsync();
        await component.Dispatched;

        var root = renderer.RefreshSnapshot().Root.ShouldNotBeNull();
        root.Children.Select(c => c.TagName).ShouldBe(["div", "span"]);
        root.Children[0].Children.Single().Text.ShouldBe("focused");
    }

    [Fact]
    public async Task DispatchByResolver_UsesTheIdOfTheCurrentRender_AfterARerenderReplacedIt()
    {
        using var renderer = TestHelpers.CreateTestRenderer();
        var component = new PerRenderHandlerComponent();
        var mounted = await renderer.MountComponentAsync(component, ParameterView.Empty, CancellationToken.None);
        var taken = ClickId(mounted.Root);

        // The handler captures a local, so each render gives it a new id and retires the old one,
        // like @onclick="() => Pick(option)" inside a @foreach.
        await component.RerenderAsync();
        await Should.ThrowAsync<ArgumentException>(() => renderer.DispatchEventAsync(_ => taken, new MouseEventArgs()));

        var dispatched = await renderer.DispatchEventAsync(root => ClickId(root), new MouseEventArgs());

        dispatched.ShouldBeTrue();
        component.ClickedInRender.ShouldBe(2);
    }

    [Fact]
    public async Task DispatchByResolver_FindingNoHandler_DispatchesNothing()
    {
        using var renderer = TestHelpers.CreateTestRenderer();
        var component = new PerRenderHandlerComponent();
        await renderer.MountComponentAsync(component, ParameterView.Empty, CancellationToken.None);

        (await renderer.DispatchEventAsync(_ => null, new MouseEventArgs())).ShouldBeFalse();

        component.ClickedInRender.ShouldBe(0);
    }

    private static ulong ClickId(Core.Vdom.VNode? root)
        => root.ShouldNotBeNull().Events.Single(e => e.Name == "onclick").HandlerId;

    private Core.Vdom.VNode? FindDiv(Core.Vdom.VNode? node)
    {
        if (node == null)
        {
            return null;
        }

        if (node.Kind == Core.Vdom.VNodeKind.Element && node.TagName == "div")
        {
            return node;
        }

        foreach (var child in node.Children)
        {
            var found = FindDiv(child);
            if (found != null)
            {
                return found;
            }
        }
        return null;
    }

    private static ConsoleRenderer CreateWidgetLayoutRenderer(out ServiceProvider serviceProvider)
    {
        var services = new ServiceCollection();
        services.AddRazorConsoleServices();
        serviceProvider = services.BuildServiceProvider();
        return TestHelpers.CreateTestRenderer(serviceProvider);
    }

    private static string RenderToText(IRenderable renderable, int maxWidth)
    {
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(TextWriter.Null),
        });

        var options = new RenderOptions(console.Profile.Capabilities, new Spectre.Console.Size(maxWidth, 25));
        var segments = renderable.Render(options, maxWidth);
        return string.Concat(segments.Select(segment => segment.IsLineBreak ? "\n" : segment.Text));
    }

    private sealed class RegionTestComponent : ComponentBase
    {
        public static RegionTestComponent? Instance;
        public RegionTestComponent() => Instance = this;

        [Parameter] public string? Value { get; set; }
        [Parameter] public bool HasAttribute { get; set; } = true;

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenRegion(0);
            builder.OpenElement(1, "div");
            if (HasAttribute)
            {
                builder.AddAttribute(2, "data-val", Value);
            }
            builder.CloseElement();
            builder.CloseRegion();
        }
    }

    private sealed class SimpleObserver(Action<ConsoleRenderer.RenderSnapshot> onNext) : IObserver<ConsoleRenderer.RenderSnapshot>
    {
        public void OnCompleted() { }
        public void OnError(Exception error) { }
        public void OnNext(ConsoleRenderer.RenderSnapshot value) => onNext(value);
    }
    private static IEnumerable<Core.Vdom.VNode> Enumerate(Core.Vdom.VNode node)
    {
        yield return node;
        foreach (var child in node.Children)
        {
            foreach (var descendant in Enumerate(child))
            {
                yield return descendant;
            }
        }
    }

    private static string ReadText(VNode? root)
        => root?.Children.FirstOrDefault()?.Text ?? string.Empty;

    private sealed class ContainerComponent : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "div");
            builder.OpenComponent<ChildComponent>(1);
            builder.CloseComponent();
            builder.CloseElement();
        }
    }

    private sealed class ChildComponent : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "span");
            builder.AddContent(1, "child");
            builder.CloseElement();
        }
    }

    private sealed class SimpleComponent : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "div");
            builder.AddContent(1, "Simple");
            builder.CloseElement();
        }
    }

#if NET9_0_OR_GREATER
    private sealed class RendererInfoComponent : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "div");
            builder.AddContent(1, $"{RendererInfo.Name} interactive={RendererInfo.IsInteractive}");
            builder.CloseElement();
        }
    }
#endif

    private sealed class PerRenderHandlerComponent : ComponentBase
    {
        private int _render;

        public int ClickedInRender { get; private set; }

        public Task RerenderAsync() => InvokeAsync(StateHasChanged);

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            var render = ++_render;
            builder.OpenElement(0, "button");
            builder.AddAttribute(1, "onclick", EventCallback.Factory.Create<MouseEventArgs>(this, () => ClickedInRender = render));
            builder.AddContent(2, $"render {render}");
            builder.CloseElement();
        }
    }

    private sealed class FocusAfterRenderComponent : ComponentBase
    {
        private bool _show;
        private bool _focused;

        public Func<Task>? AfterShow { get; set; }

        public Task Dispatched { get; private set; } = Task.CompletedTask;

        public Task ShowAsync()
            => InvokeAsync(() =>
            {
                _show = true;
                StateHasChanged();
            });

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "onfocus", EventCallback.Factory.Create<FocusEventArgs>(this, OnFocus));
            builder.AddContent(2, _focused ? "focused" : "blurred");
            builder.CloseElement();
            if (_show)
            {
                builder.OpenElement(3, "span");
                builder.AddContent(4, "item");
                builder.CloseElement();
            }
        }

        protected override void OnAfterRender(bool firstRender)
        {
            if (_show && AfterShow is { } dispatch)
            {
                AfterShow = null;
                Dispatched = dispatch();
            }
        }

        private void OnFocus() => _focused = true;
    }

    private sealed class BurstRenderComponent : ComponentBase
    {
        private int _value;

        public Task SetValueAsync(int value)
            => InvokeAsync(() =>
            {
                _value = value;
                StateHasChanged();
            });

        public Task IncrementAsync()
            => InvokeAsync(() =>
            {
                _value++;
                StateHasChanged();
            });

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "div");
            builder.AddContent(1, _value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            builder.CloseElement();
        }
    }

    private sealed class BlockingObserver : IObserver<ConsoleRenderer.RenderSnapshot>
    {
        private readonly TaskCompletionSource _blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentQueue<int> _values = new();

        public IReadOnlyCollection<int> Values => _values.ToArray();

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(ConsoleRenderer.RenderSnapshot value)
        {
            var snapshotValue = ReadValue(value.Root);
            _values.Enqueue(snapshotValue);

            // Block on the first update, not on a second call: that can be Subscribe's replay on the test's own thread.
            if (snapshotValue == 1 && _blocked.TrySetResult())
            {
                _released.Task.GetAwaiter().GetResult();
            }
        }

        public Task WaitUntilBlockedAsync(CancellationToken cancellationToken)
            => _blocked.Task.WaitAsync(cancellationToken);

        public async Task WaitForValueAsync(int value, CancellationToken cancellationToken)
        {
            while (!_values.Contains(value))
            {
                await Task.Delay(10, cancellationToken).ConfigureAwait(false);
            }
        }

        public void Release()
            => _released.TrySetResult();

        private static int ReadValue(VNode? root)
        {
            var text = root?.Children.FirstOrDefault()?.Text;
            return int.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var value)
                ? value
                : -1;
        }
    }

    private sealed class SpinnerComponent : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "class", "spinner");
            builder.AddAttribute(2, "data-spinner", "true");
            builder.AddAttribute(3, "data-spinner-type", "Dots");
            builder.AddAttribute(4, "data-message", "Loading");
            builder.CloseElement();
        }
    }

    private sealed class HookedRowsComponent : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "class", "rows");
            builder.AddAttribute(2, IVNodeIdAccessor.HookAttributeName, "root-hook");

            builder.OpenElement(3, "span");
            builder.AddAttribute(4, IVNodeIdAccessor.HookAttributeName, "first-hook");
            builder.AddAttribute(5, "data-focus-key", "first-focus");
            builder.AddContent(6, "A");
            builder.CloseElement();

            builder.OpenElement(7, "span");
            builder.AddContent(8, "B");
            builder.CloseElement();

            builder.CloseElement();
        }
    }

    private sealed class KeyedListComponent : ComponentBase
    {
        public static KeyedListComponent? Instance { get; private set; }

        [Parameter]
        public string[] Items { get; set; } = [];

        protected override void OnInitialized() => Instance = this;

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "div");
            foreach (var item in Items)
            {
                builder.OpenElement(1, "span");
                builder.SetKey(item);
                builder.AddContent(2, item);
                builder.CloseElement();
            }

            builder.CloseElement();
        }
    }

    private sealed class ParameterComponent : ComponentBase
    {
        [Parameter]
        public string? Text { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "div");
            builder.AddContent(1, Text ?? "Empty");
            builder.CloseElement();
        }
    }

    // Renders again from its first OnAfterRender, in the same dispatcher turn as the mount's first render.
    private sealed class RenderTwiceWhileMountingComponent : ComponentBase
    {
        private bool _loaded;

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "span");
            builder.AddContent(1, _loaded ? "loaded" : "loading");
            builder.CloseElement();
        }

        protected override void OnAfterRender(bool firstRender)
        {
            if (firstRender)
            {
                _loaded = true;
                StateHasChanged();
            }
        }
    }
}
#pragma warning restore BL0006
