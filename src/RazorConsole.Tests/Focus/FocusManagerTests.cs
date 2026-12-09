// Copyright (c) RazorConsole. All rights reserved.

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using RazorConsole.Core.Focus;
using RazorConsole.Core.Rendering;
using RazorConsole.Core.Vdom;

namespace RazorConsole.Tests.Focus;

public sealed class FocusManagerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Navigation_StartsOnTheFirstTarget_AndWrapsBothWays()
    {
        var manager = new FocusManager();
        await RenderAsync(manager, Spans("first", "second", "third"));
        manager.HasFocusables.ShouldBeTrue();
        manager.CurrentFocusKey.ShouldBe("first");

        (await manager.FocusNextAsync(Token)).ShouldBeTrue();
        manager.CurrentFocusKey.ShouldBe("second");
        await manager.FocusNextAsync(Token);
        await manager.FocusNextAsync(Token);
        manager.CurrentFocusKey.ShouldBe("first");
        (await manager.FocusPreviousAsync(Token)).ShouldBeTrue();
        manager.CurrentFocusKey.ShouldBe("third");
    }

    [Fact]
    public async Task GetFocusTargets_ReturnsFocusOrderWithTheFocusedTargetMarked()
    {
        var manager = new FocusManager();
        manager.GetFocusTargets().ShouldBeEmpty();
        await RenderAsync(manager, Spans("first", "second", "third"));
        await manager.FocusNextAsync(Token);

        var targets = manager.GetFocusTargets();

        targets.Select(t => t.Key).ShouldBe(["first", "second", "third"]);
        targets.Select(t => t.IsFocused).ShouldBe([false, true, false]);
        targets.Select(t => t.VNodeId).ShouldBe(["node-first", "node-second", "node-third"]);
    }

    [Fact]
    public async Task FirstRender_SelectsElementWithInteractiveEventsWhenNoFocusableAttribute()
    {
        var manager = new FocusManager();
        var button = VNode.CreateElement("button");
        button.SetKey("interactive");
        button.SetEvent("onclick", 1UL);

        await RenderAsync(manager, Root(VNode.CreateText("label"), button));

        manager.CurrentFocusKey.ShouldBe("interactive");
    }

    [Fact]
    public async Task FocusChange_DispatchesFocusEvents()
    {
        var dispatcher = new TestFocusEventDispatcher();
        var manager = new FocusManager(dispatcher);
        dispatcher.RenderedRoot = Root(Input("first", 1), Input("second", 4));

        await RenderAsync(manager, dispatcher.RenderedRoot);
        dispatcher.Events.ShouldBe([("focusin", 2UL), ("focus", 1UL)]);
        dispatcher.Events.Clear();
        await manager.FocusNextAsync(Token);

        dispatcher.Events.ShouldBe([("focusout", 3UL), ("focusin", 5UL), ("focus", 4UL)]);
    }

    [Fact]
    public async Task OnRender_RefocusesTheFirstTarget_WhenTheFocusedElementIsRemoved()
    {
        var dispatcher = new TestFocusEventDispatcher();
        var manager = new FocusManager(dispatcher);
        var (first, second, third) = (Input("first", 1), Input("second", 4), Input("third", 7));
        dispatcher.RenderedRoot = Root(first, second, third);
        await RenderAsync(manager, dispatcher.RenderedRoot);
        await manager.FocusNextAsync(Token);
        dispatcher.Events.Clear();

        // The removed element gets no focusout: the render that removed it also retired its handlers.
        dispatcher.RenderedRoot = Root(first, third);
        ((IRenderTracker)manager).OnRender(new ConsoleRenderer.RenderSnapshot(dispatcher.RenderedRoot, null, []));
        manager.CurrentFocusKey.ShouldBe("first");
        await manager.WhenRenderFocusChangesDeliveredAsync();
        await manager.FocusAsync("third", Token);

        manager.CurrentFocusKey.ShouldBe("third");
        dispatcher.Events.ShouldBe([("focusin", 2UL), ("focus", 1UL), ("focusout", 3UL), ("focusin", 8UL), ("focus", 7UL)]);
    }

    [Fact]
    public async Task OnRender_ClearsFocusWhenAllElementsRemoved()
    {
        var manager = new FocusManager();
        await RenderAsync(manager, Spans("first", "second"));

        await RenderAsync(manager, Spans());

        manager.HasFocusables.ShouldBeFalse();
        manager.CurrentFocusKey.ShouldBeNull();
    }

    [Fact]
    public async Task OnRender_FocusStaysOnTheSameNode_WhenARenderMovesIt()
    {
        var manager = new FocusManager();
        var (save, cancel) = (Button(), Button());
        var root = Root(save, cancel);
        await RenderAsync(manager, root);
        await manager.FocusNextAsync(Token);
        manager.CurrentFocusKey.ShouldBe(cancel.ID);

        // A button inserted ahead moves "cancel" to another position: the focus is the node, and so is its key.
        root.InsertChild(0, Button());
        await RenderAsync(manager, root);

        manager.TryGetFocusedTarget(out var focused).ShouldBeTrue();
        focused!.VNodeId.ShouldBe(cancel.ID);
        manager.CurrentFocusKey.ShouldBe(cancel.ID);
    }

    [Fact]
    public async Task OnRender_FocusMovesToTheFirstTarget_WhenTheFocusedNodeIsReplaced()
    {
        var manager = new FocusManager();
        await RenderAsync(manager, Spans("first", "second"));
        (await manager.FocusAsync("second", Token)).ShouldBeTrue();

        // A new node with the same key, like a DOM element that is removed and created again.
        var replaced = Spans("first", "second");
        replaced.Children[1].ID = "another-node";
        await RenderAsync(manager, replaced);

        manager.CurrentFocusKey.ShouldBe("first");
    }

    [Fact]
    public async Task FocusOrder_OrderedElementsComeFirst_ThenDomOrder()
    {
        var manager = new FocusManager();
        var (first, third, second, fourth) = (Span("first"), Span("third"), Span("second"), Span("fourth"));
        third.SetAttribute("data-focus-order", "3");
        second.SetAttribute("data-focus-order", "2");
        await RenderAsync(manager, Root(first, third, second, fourth));

        var visited = new List<string?> { manager.CurrentFocusKey };
        for (var i = 0; i < 4; i++)
        {
            await manager.FocusNextAsync(Token);
            visited.Add(manager.CurrentFocusKey);
        }

        visited.ShouldBe(["second", "third", "first", "fourth", "second"]);
    }

    [Fact]
    public async Task FocusAsync_KeyedConditionalComponent_FindsTarget()
    {
        using var renderer = TestHelpers.CreateTestRenderer();
        var host = new KeyedConditionalHost();
        var manager = new FocusManager();
        await renderer.MountComponentAsync(host, ParameterView.Empty, Token);
        using var tracking = await renderer.TrackAsync(manager);

        await renderer.Dispatcher.InvokeAsync(() => host.SetParametersAsync(
            ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(KeyedConditionalHost.ShowSecond)] = true })));

        (await manager.FocusAsync("test", Token)).ShouldBeTrue();
        manager.CurrentFocusKey.ShouldBe("test");
    }

    [Fact]
    public async Task FocusAsync_TargetNotYetRendered_AppliesOnceWhenTargetAppears()
    {
        var manager = new FocusManager();
        await RenderAsync(manager, Spans("first"));
        (await manager.FocusAsync("later", Token)).ShouldBeFalse();

        // Renders before the target exists keep the request.
        await RenderAsync(manager, Spans("first"));
        manager.CurrentFocusKey.ShouldBe("first");
        await RenderAsync(manager, Spans("first", "later"));
        manager.CurrentFocusKey.ShouldBe("later");

        await manager.FocusNextAsync(Token);
        await RenderAsync(manager, Spans("first", "later"));
        manager.CurrentFocusKey.ShouldBe("first");
    }

    [Fact]
    public async Task FocusAsync_TargetNotYetRendered_IsCancelledByTabNavigation()
    {
        var manager = new FocusManager();
        await RenderAsync(manager, Spans("first", "second"));

        (await manager.FocusAsync("later", Token)).ShouldBeFalse();
        await manager.FocusNextAsync(Token);
        await RenderAsync(manager, Spans("first", "second", "later"));

        manager.CurrentFocusKey.ShouldBe("second");
    }

    [Fact]
    public async Task FirstRender_GivesTheFocusToTheElementRequestedWhileMounting()
    {
        // Components can ask for focus while mounting, before tracking hands the manager its first render.
        var manager = new FocusManager();
        (await manager.FocusAsync("second", Token)).ShouldBeFalse();

        await RenderAsync(manager, Spans("first", "second"));

        manager.CurrentFocusKey.ShouldBe("second");
    }

    [Fact]
    public async Task FocusChange_PreviousTargetRerendered_FocusOutReachesItsNewHandler()
    {
        var dispatcher = new TestFocusEventDispatcher();
        var manager = new FocusManager(dispatcher);
        dispatcher.RenderedRoot = Root(Input("first", 1), Input("second", 4));
        await RenderAsync(manager, dispatcher.RenderedRoot);

        // "first" re-renders (new handler ids) before FocusManager sees that render.
        dispatcher.RenderedRoot = Root(Input("first", 11), Input("second", 4));
        (await manager.FocusAsync("second", Token)).ShouldBeTrue();

        dispatcher.Events.ShouldContain(("focusout", 13UL));
        dispatcher.Events.ShouldContain(("focus", 4UL));
        dispatcher.Events.ShouldNotContain(("focusout", 3UL));
    }

    [Fact]
    public async Task FocusEvent_ReachingTheDispatcherAfterFocusMovedOn_IsDropped()
    {
        var dispatcher = new TestFocusEventDispatcher { Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        var manager = new FocusManager(dispatcher);
        dispatcher.RenderedRoot = Root(Input("first", 1), Input("second", 4));

        // "first" takes focus, but its focus events wait for the busy dispatcher; meanwhile focus moves on.
        ((IRenderTracker)manager).OnRender(new ConsoleRenderer.RenderSnapshot(dispatcher.RenderedRoot, null, []));
        var focusSecond = manager.FocusAsync("second", Token);
        dispatcher.Gate.SetResult();
        (await focusSecond).ShouldBeTrue();
        await manager.WhenRenderFocusChangesDeliveredAsync();

        manager.CurrentFocusKey.ShouldBe("second");
        dispatcher.Events.ShouldNotContain(("focusin", 2UL));
        dispatcher.Events.ShouldNotContain(("focus", 1UL));
        dispatcher.Events.ShouldContain(("focus", 4UL));
    }

    [Fact]
    public async Task FocusChange_TargetsNoLongerRendered_AreSkipped()
    {
        var dispatcher = new TestFocusEventDispatcher();
        var manager = new FocusManager(dispatcher);
        dispatcher.RenderedRoot = Root(Input("first", 1), Input("second", 4));
        await RenderAsync(manager, dispatcher.RenderedRoot);
        dispatcher.Events.Clear();

        // Both inputs are gone from the current render; FocusManager has not seen that render yet.
        dispatcher.RenderedRoot = Root();
        (await manager.FocusAsync("second", Token)).ShouldBeTrue();

        manager.CurrentFocusKey.ShouldBe("second");
        dispatcher.Events.ShouldBeEmpty();
    }

    // A render reaches the manager as the renderer would hand it over, and the focus events it causes are delivered.
    private static async Task RenderAsync(FocusManager manager, VNode root)
    {
        ((IRenderTracker)manager).OnRender(new ConsoleRenderer.RenderSnapshot(root, null, []));
        await manager.WhenRenderFocusChangesDeliveredAsync();
    }

    private static VNode Root(params VNode[] children)
    {
        var root = VNode.CreateElement("div");
        foreach (var child in children)
        {
            root.AddChild(child);
        }

        return root;
    }

    // The same node identity for a key in every render, as the renderer keeps an element that a render does not replace.
    private static VNode Span(string key)
    {
        var span = VNode.CreateElement("span");
        span.ID = "node-" + key;
        span.SetKey(key);
        span.SetAttribute("data-focusable", "true");
        return span;
    }

    private static VNode Spans(params string[] keys) => Root([.. keys.Select(Span)]);

    private static VNode Button()
    {
        var button = VNode.CreateElement("button");
        button.SetEvent("onclick", 1UL);
        return button;
    }

    private static VNode Input(string key, ulong firstHandlerId)
    {
        var input = Span(key);
        input.SetEvent("onfocus", firstHandlerId);
        input.SetEvent("onfocusin", firstHandlerId + 1);
        input.SetEvent("onfocusout", firstHandlerId + 2);
        return input;
    }

    private sealed class TestFocusEventDispatcher : IRenderEventDispatcher
    {
        public List<(string EventType, ulong HandlerId)> Events { get; } = [];

        /// <summary>The root of the renderer's current render: handler ids are resolved from it, as the renderer does.</summary>
        public VNode? RenderedRoot { get; set; }

        /// <summary>When set, every dispatch waits for it before resolving, like a busy renderer dispatcher.</summary>
        public TaskCompletionSource? Gate { get; init; }

        public Task InvokeAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }

        public async Task<bool> DispatchAsync(Func<VNode?, ulong?> resolveHandlerId, EventArgs eventArgs, CancellationToken cancellationToken)
        {
            if (Gate is not null)
            {
                await Gate.Task.WaitAsync(cancellationToken);
            }

            if (resolveHandlerId(RenderedRoot) is not { } handlerId)
            {
                return false;
            }

            lock (Events)
            {
                Events.Add((((FocusEventArgs)eventArgs).Type ?? string.Empty, handlerId));
            }

            return true;
        }
    }

    private sealed class KeyedConditionalHost : ComponentBase
    {
        [Parameter]
        public bool ShowSecond { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "div");
            Leaf(builder, 1, key: null);
            if (ShowSecond)
            {
                Leaf(builder, 10, key: "test");
            }

            builder.CloseElement();
        }

        private static void Leaf(RenderTreeBuilder builder, int sequence, string? key)
        {
            builder.OpenComponent<FocusableLeaf>(sequence);
            if (key is not null)
            {
                builder.SetKey(key);
            }

            builder.CloseComponent();
        }
    }

    private sealed class FocusableLeaf : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "data-focusable", "true");
            builder.CloseElement();
        }
    }
}
