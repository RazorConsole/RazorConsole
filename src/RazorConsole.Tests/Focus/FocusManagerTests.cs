// Copyright (c) RazorConsole. All rights reserved.

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using RazorConsole.Core.Controllers;
using RazorConsole.Core.Focus;
using RazorConsole.Core.Rendering;
using RazorConsole.Core.Rendering.ComponentMarkup;
using RazorConsole.Core.Vdom;
using Spectre.Console.Rendering;

namespace RazorConsole.Tests.Focus;

public sealed class FocusManagerTests
{
    [Fact]
    public async Task BeginSession_SelectsFirstFocusable()
    {
        var manager = new FocusManager();
        var keys = new[] { "first", "second" };
        var initial = CreateView(keys, focusedKey: null);

        using var context = ConsoleLiveDisplayContext.CreateForTesting(
            new TestCanvas(),
            initial,
            new VdomDiffService());
        using var session = manager.BeginSession(context, initial, CancellationToken.None);
        await session.InitializationTask;

        PushInitialSnapshot(manager, initial);

        manager.HasFocusables.ShouldBeTrue();
        manager.CurrentFocusKey.ShouldBe("first");
    }

    [Fact]
    public async Task FocusPreviousAsync_WrapsAround()
    {
        var manager = new FocusManager();
        var keys = new[] { "first", "second", "third" };
        var initial = CreateView(keys, focusedKey: null);

        using var context = ConsoleLiveDisplayContext.CreateForTesting(
            new TestCanvas(),
            initial,
            new VdomDiffService());
        using var session = manager.BeginSession(context, initial, CancellationToken.None);
        await session.InitializationTask;

        PushInitialSnapshot(manager, initial);

        await manager.FocusNextAsync(session.Token);
        await manager.FocusNextAsync(session.Token);
        manager.CurrentFocusKey.ShouldBe("third");

        var changed = await manager.FocusPreviousAsync(session.Token);

        changed.ShouldBeTrue();
        manager.CurrentFocusKey.ShouldBe("second");
    }

    [Fact]
    public async Task GetFocusTargets_ReturnsFocusOrderWithTheFocusedTargetMarked()
    {
        var manager = new FocusManager();
        manager.GetFocusTargets().ShouldBeEmpty();

        var keys = new[] { "first", "second", "third" };
        var initial = CreateView(keys, focusedKey: null);

        using var context = ConsoleLiveDisplayContext.CreateForTesting(
            new TestCanvas(),
            initial,
            new VdomDiffService());
        using var session = manager.BeginSession(context, initial, CancellationToken.None);
        await session.InitializationTask;

        PushInitialSnapshot(manager, initial);
        await manager.FocusNextAsync(session.Token);

        var targets = manager.GetFocusTargets();

        targets.Select(t => t.Key).ShouldBe(keys);
        targets.Select(t => t.IsFocused).ShouldBe([false, true, false]);
        targets.ShouldAllBe(t => !string.IsNullOrEmpty(t.VNodeId));
    }

    [Fact]
    public async Task BeginSession_SelectsElementWithInteractiveEventsWhenNoFocusableAttribute()
    {
        var manager = new FocusManager();

        var interactive = VNode.CreateElement("button");
        interactive.SetKey("interactive");
        interactive.SetEvent("onclick", 1UL);
        interactive.AddChild(VNode.CreateText("Click"));

        var root = VNode.CreateElement("div");
        root.AddChild(interactive);

        var view = ConsoleViewResult.Create(
            "interactive",
            root,
            TestFrames.Of(new FakeRenderable("interactive")),
            Array.Empty<IAnimatedConsoleRenderable>());

        using var context = ConsoleLiveDisplayContext.CreateForTesting(
            new TestCanvas(),
            view,
            new VdomDiffService());

        using var session = manager.BeginSession(context, view, CancellationToken.None);
        await session.InitializationTask;

        PushInitialSnapshot(manager, view);

        manager.HasFocusables.ShouldBeTrue();
        manager.CurrentFocusKey.ShouldBe("interactive");
    }

    [Fact]
    public async Task FocusChange_DispatchesFocusEvents()
    {
        var dispatcher = new TestFocusEventDispatcher();
        var manager = new FocusManager(dispatcher);

        var first = VNode.CreateElement("input");
        first.SetKey("first");
        first.SetEvent("onfocus", 1UL);
        first.SetEvent("onfocusin", 2UL);
        first.SetEvent("onfocusout", 3UL);

        var second = VNode.CreateElement("input");
        second.SetKey("second");
        second.SetEvent("onfocus", 4UL);
        second.SetEvent("onfocusin", 5UL);
        second.SetEvent("onfocusout", 6UL);

        var root = VNode.CreateElement("div");
        root.AddChild(first);
        root.AddChild(second);
        dispatcher.RenderedRoot = root;

        var view = ConsoleViewResult.Create(
            "focus",
            root,
            TestFrames.Of(new FakeRenderable("focus")),
            Array.Empty<IAnimatedConsoleRenderable>());

        using var context = ConsoleLiveDisplayContext.CreateForTesting(
            new TestCanvas(),
            view,
            new VdomDiffService());

        using var session = manager.BeginSession(context, view, CancellationToken.None);
        await session.InitializationTask;

        PushInitialSnapshot(manager, view);

        dispatcher.Events.ShouldBe(new[]
        {
            ("focusin", 2UL),
            ("focus", 1UL)
        });

        dispatcher.Events.Clear();

        await manager.FocusNextAsync(session.Token);

        dispatcher.Events.ShouldBe(new[]
        {
            ("focusout", 3UL),
            ("focusin", 5UL),
            ("focus", 4UL)
        });
    }

    [Fact]
    public async Task FocusNextAsync_AdvancesFocus()
    {
        var manager = new FocusManager();
        var keys = new[] { "first", "second", "third" };
        var initial = CreateView(keys, focusedKey: null);

        using var context = ConsoleLiveDisplayContext.CreateForTesting(
            new TestCanvas(),
            initial,
            new VdomDiffService());
        using var session = manager.BeginSession(context, initial, CancellationToken.None);
        await session.InitializationTask;

        PushInitialSnapshot(manager, initial);

        manager.HasFocusables.ShouldBeTrue();
        manager.CurrentFocusKey.ShouldBe("first");

        var changed = await manager.FocusNextAsync(session.Token);

        changed.ShouldBeTrue();
        manager.CurrentFocusKey.ShouldBe("second");
    }

    [Fact]
    public async Task OnNext_AutomaticallyRefocusesWhenCurrentElementRemoved()
    {
        var dispatcher = new TestFocusEventDispatcher();
        var manager = new FocusManager(dispatcher);

        var first = VNode.CreateElement("input");
        first.SetKey("first");
        first.SetEvent("onfocus", 1UL);
        first.SetEvent("onfocusin", 2UL);
        first.SetEvent("onfocusout", 3UL);

        var second = VNode.CreateElement("input");
        second.SetKey("second");
        second.SetEvent("onfocus", 4UL);
        second.SetEvent("onfocusin", 5UL);
        second.SetEvent("onfocusout", 6UL);

        var third = VNode.CreateElement("input");
        third.SetKey("third");
        third.SetEvent("onfocus", 7UL);
        third.SetEvent("onfocusin", 8UL);
        third.SetEvent("onfocusout", 9UL);

        var root = VNode.CreateElement("div");
        root.AddChild(first);
        root.AddChild(second);
        root.AddChild(third);
        dispatcher.RenderedRoot = root;

        var view = ConsoleViewResult.Create(
            "focus",
            root,
            TestFrames.Of(new FakeRenderable("focus")),
            Array.Empty<IAnimatedConsoleRenderable>());

        using var context = ConsoleLiveDisplayContext.CreateForTesting(
            new TestCanvas(),
            view,
            new VdomDiffService());
        using var session = manager.BeginSession(context, view, CancellationToken.None);
        await session.InitializationTask;

        PushInitialSnapshot(manager, view);

        manager.CurrentFocusKey.ShouldBe("first");

        // Move focus to the second element
        await manager.FocusNextAsync(session.Token);
        manager.CurrentFocusKey.ShouldBe("second");

        dispatcher.Events.Clear();

        // Remove the currently focused element (second) from the render list
        var updatedRoot = VNode.CreateElement("div");
        updatedRoot.AddChild(first);
        updatedRoot.AddChild(third);
        dispatcher.RenderedRoot = updatedRoot;

        var updatedView = ConsoleViewResult.Create(
            "focus",
            updatedRoot,
            TestFrames.Of(new FakeRenderable("focus")),
            Array.Empty<IAnimatedConsoleRenderable>());

        var snapshot = new ConsoleRenderer.RenderSnapshot(
            updatedView.VdomRoot!,
            updatedView.Source,
            updatedView.AnimatedRenderables);

        ((IObserver<ConsoleRenderer.RenderSnapshot>)manager).OnNext(snapshot);
        await manager.FocusAsync("third", CancellationToken.None);

        // Wait a bit for the async dispatch to complete
        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);

        // Focus should be on third after explicit focus call
        manager.CurrentFocusKey.ShouldBe("third");

        // Focus events should have been dispatched from both auto-refocus and explicit focus. The removed second
        // element gets no focusout: the render that removed it also retired its handlers.
        dispatcher.Events.ShouldBe(new[]
        {
            ("focusin", 2UL),   // first gains focus (auto-refocus)
            ("focus", 1UL),     // first focus event (auto-refocus)
            ("focusout", 3UL),  // first loses focus
            ("focusin", 8UL),   // third gains focus
            ("focus", 7UL)     // third focus event
        });
    }

    [Fact]
    public async Task OnNext_ClearsFocusWhenAllElementsRemoved()
    {
        var manager = new FocusManager();
        var keys = new[] { "first", "second" };
        var initial = CreateView(keys, focusedKey: null);

        using var context = ConsoleLiveDisplayContext.CreateForTesting(
            new TestCanvas(),
            initial,
            new VdomDiffService());
        using var session = manager.BeginSession(context, initial, CancellationToken.None);
        await session.InitializationTask;

        PushInitialSnapshot(manager, initial);

        manager.HasFocusables.ShouldBeTrue();
        manager.CurrentFocusKey.ShouldBe("first");

        // Remove all focusable elements
        var emptyView = CreateView(Array.Empty<string>(), focusedKey: null);
        var snapshot = new ConsoleRenderer.RenderSnapshot(
            emptyView.VdomRoot!,
            emptyView.Source,
            emptyView.AnimatedRenderables);

        ((IObserver<ConsoleRenderer.RenderSnapshot>)manager).OnNext(snapshot);

        // Focus should be cleared
        manager.HasFocusables.ShouldBeFalse();
        manager.CurrentFocusKey.ShouldBeNull();
    }

    [Fact]
    public async Task WaitForSnapshotAsync_CompletesOnceASnapshotWithThatSequenceIsProcessed()
    {
        var manager = new FocusManager();
        var view = CreateView(["first"], focusedKey: null);
        var observer = (IObserver<ConsoleRenderer.RenderSnapshot>)manager;
        var snapshot = new ConsoleRenderer.RenderSnapshot(view.VdomRoot!, view.Source, view.AnimatedRenderables);
        var token = TestContext.Current.CancellationToken;

        manager.SnapshotSequence.ShouldBe(0);
        (await manager.WaitForSnapshotAsync(0, TimeSpan.Zero, token)).ShouldBeTrue();

        var waiting = manager.WaitForSnapshotAsync(3, TimeSpan.FromSeconds(30), token);
        observer.OnNext(snapshot with { Sequence = 2 });
        waiting.IsCompleted.ShouldBeFalse();

        observer.OnNext(snapshot with { Sequence = 3 });
        (await waiting).ShouldBeTrue();

        // An older snapshot never lowers it, so a replay cannot make a caught-up manager wait again.
        observer.OnNext(snapshot with { Sequence = 1 });
        manager.SnapshotSequence.ShouldBe(3);
    }

    [Fact]
    public async Task WaitForSnapshotAsync_ReturnsFalseWhenTheSnapshotDoesNotComeInTime()
    {
        var manager = new FocusManager();

        (await manager.WaitForSnapshotAsync(5, TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken)).ShouldBeFalse();
    }

    [Fact]
    public async Task FocusOrder_RespectsFocusOrderAttribute()
    {
        var manager = new FocusManager();

        // Create elements with out-of-order focus-order attributes
        // DOM order: fourth(4), second(2), third(3)
        // Expected focus order: second(2), third(3), fourth(4)
        var fourth = VNode.CreateElement("button");
        fourth.SetKey("fourth");
        fourth.SetAttribute("data-focusable", "true");
        fourth.SetAttribute("data-focus-order", "4");
        fourth.SetEvent("onclick", 1UL);

        var second = VNode.CreateElement("button");
        second.SetKey("second");
        second.SetAttribute("data-focusable", "true");
        second.SetAttribute("data-focus-order", "2");
        second.SetEvent("onclick", 2UL);

        var third = VNode.CreateElement("button");
        third.SetKey("third");
        third.SetAttribute("data-focusable", "true");
        third.SetAttribute("data-focus-order", "3");
        third.SetEvent("onclick", 3UL);

        var root = VNode.CreateElement("div");
        root.AddChild(fourth);
        root.AddChild(second);
        root.AddChild(third);

        var view = ConsoleViewResult.Create(
            "focus-order",
            root,
            TestFrames.Of(new FakeRenderable("focus-order")),
            Array.Empty<IAnimatedConsoleRenderable>());

        using var context = ConsoleLiveDisplayContext.CreateForTesting(
            new TestCanvas(),
            view,
            new VdomDiffService());

        using var session = manager.BeginSession(context, view, CancellationToken.None);
        await session.InitializationTask;

        PushInitialSnapshot(manager, view);

        // First focus should be on element with order 2
        manager.CurrentFocusKey.ShouldBe("second");

        // Next should be element with order 3
        await manager.FocusNextAsync(session.Token);
        manager.CurrentFocusKey.ShouldBe("third");

        // Next should be element with order 4
        await manager.FocusNextAsync(session.Token);
        manager.CurrentFocusKey.ShouldBe("fourth");

        // Next should wrap to element with order 2
        await manager.FocusNextAsync(session.Token);
        manager.CurrentFocusKey.ShouldBe("second");
    }

    [Fact]
    public async Task FocusOrder_MixedWithoutOrderAttribute()
    {
        var manager = new FocusManager();

        // Create elements with mixed focus-order attributes
        // DOM order: first(no order), third(3), second(2), fourth(no order)
        // Expected focus order: second(2), third(3), first(no order), fourth(no order)
        var first = VNode.CreateElement("button");
        first.SetKey("first");
        first.SetAttribute("data-focusable", "true");
        first.SetEvent("onclick", 1UL);

        var third = VNode.CreateElement("button");
        third.SetKey("third");
        third.SetAttribute("data-focusable", "true");
        third.SetAttribute("data-focus-order", "3");
        third.SetEvent("onclick", 2UL);

        var second = VNode.CreateElement("button");
        second.SetKey("second");
        second.SetAttribute("data-focusable", "true");
        second.SetAttribute("data-focus-order", "2");
        second.SetEvent("onclick", 3UL);

        var fourth = VNode.CreateElement("button");
        fourth.SetKey("fourth");
        fourth.SetAttribute("data-focusable", "true");
        fourth.SetEvent("onclick", 4UL);

        var root = VNode.CreateElement("div");
        root.AddChild(first);
        root.AddChild(third);
        root.AddChild(second);
        root.AddChild(fourth);

        var view = ConsoleViewResult.Create(
            "focus-order",
            root,
            TestFrames.Of(new FakeRenderable("focus-order")),
            Array.Empty<IAnimatedConsoleRenderable>());

        using var context = ConsoleLiveDisplayContext.CreateForTesting(
            new TestCanvas(),
            view,
            new VdomDiffService());

        using var session = manager.BeginSession(context, view, CancellationToken.None);
        await session.InitializationTask;

        PushInitialSnapshot(manager, view);

        // First focus should be on element with order 2
        manager.CurrentFocusKey.ShouldBe("second");

        // Next should be element with order 3
        await manager.FocusNextAsync(session.Token);
        manager.CurrentFocusKey.ShouldBe("third");

        // Next should be first element without order (DOM order)
        await manager.FocusNextAsync(session.Token);
        manager.CurrentFocusKey.ShouldBe("first");

        // Next should be fourth element without order (DOM order)
        await manager.FocusNextAsync(session.Token);
        manager.CurrentFocusKey.ShouldBe("fourth");

        // Next should wrap to element with order 2
        await manager.FocusNextAsync(session.Token);
        manager.CurrentFocusKey.ShouldBe("second");
    }

    [Fact]
    public async Task FocusAsync_KeyedConditionalComponent_FindsTarget()
    {
        using var renderer = TestHelpers.CreateTestRenderer();
        var host = new KeyedConditionalHost();

        var initialSnapshot = await renderer.MountComponentAsync(host, ParameterView.Empty, CancellationToken.None);
        var initialSource = initialSnapshot.Source.ShouldNotBeNull();
        var initialView = ConsoleViewResult.Create(
            "repro307-initial",
            initialSnapshot.Root!,
            initialSource,
            initialSnapshot.AnimatedRenderables);

        var manager = new FocusManager();
        using var context = ConsoleLiveDisplayContext.CreateForTesting(
            new TestCanvas(),
            initialView,
            new VdomDiffService());
        using var session = manager.BeginSession(context, initialView, CancellationToken.None);
        await session.InitializationTask;

        PushSnapshot(manager, initialSnapshot);

        var updateReceived = new TaskCompletionSource<bool>();
        using var subscription = renderer.Subscribe(new SnapshotObserver(snapshot =>
        {
            PushSnapshot(manager, snapshot);

            if (HasFocusableCount(snapshot.Root, 2))
            {
                updateReceived.TrySetResult(true);
            }
        }));

        await renderer.Dispatcher.InvokeAsync(async () =>
            await host.SetParametersAsync(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                { nameof(KeyedConditionalHost.ShowSecond), true }
            })));

        await updateReceived.Task.WaitAsync(TimeSpan.FromSeconds(2), Xunit.TestContext.Current.CancellationToken);

        var focusedByKey = await manager.FocusAsync("test", session.Token);

        focusedByKey.ShouldBeTrue();
        manager.CurrentFocusKey.ShouldBe("test");
    }

    [Fact]
    public async Task FocusAsync_TargetNotYetRendered_AppliesWhenTargetAppears()
    {
        var manager = new FocusManager();
        var initial = CreateView(new[] { "first" }, focusedKey: null);

        using var context = ConsoleLiveDisplayContext.CreateForTesting(
            new TestCanvas(),
            initial,
            new VdomDiffService());
        using var session = manager.BeginSession(context, initial, CancellationToken.None);
        await session.InitializationTask;

        PushInitialSnapshot(manager, initial);

        manager.CurrentFocusKey.ShouldBe("first");

        var focusedImmediately = await manager.FocusAsync("later", CancellationToken.None);
        focusedImmediately.ShouldBeFalse();
        manager.CurrentFocusKey.ShouldBe("first");

        var updated = CreateView(new[] { "first", "later" }, focusedKey: null);
        PushInitialSnapshot(manager, updated);

        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);

        manager.CurrentFocusKey.ShouldBe("later");
    }

    [Fact]
    public async Task FocusAsync_TargetNotYetRendered_PendingClearsAfterMatch()
    {
        var manager = new FocusManager();
        var initial = CreateView(new[] { "first" }, focusedKey: null);

        using var context = ConsoleLiveDisplayContext.CreateForTesting(
            new TestCanvas(),
            initial,
            new VdomDiffService());
        using var session = manager.BeginSession(context, initial, CancellationToken.None);
        await session.InitializationTask;

        PushInitialSnapshot(manager, initial);

        var focusedImmediately = await manager.FocusAsync("later", CancellationToken.None);
        focusedImmediately.ShouldBeFalse();

        var updated = CreateView(new[] { "first", "later" }, focusedKey: null);
        PushInitialSnapshot(manager, updated);

        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);
        manager.CurrentFocusKey.ShouldBe("later");

        await manager.FocusNextAsync(session.Token);
        manager.CurrentFocusKey.ShouldBe("first");
    }

    [Fact]
    public async Task FocusAsync_TargetNotYetRendered_SurvivesSnapshotsWithoutIt()
    {
        var manager = new FocusManager();
        var initial = CreateView(new[] { "first" }, focusedKey: null);

        using var context = ConsoleLiveDisplayContext.CreateForTesting(
            new TestCanvas(),
            initial,
            new VdomDiffService());
        using var session = manager.BeginSession(context, initial, CancellationToken.None);
        await session.InitializationTask;

        PushInitialSnapshot(manager, initial);

        (await manager.FocusAsync("later", CancellationToken.None)).ShouldBeFalse();

        // Snapshots rendered before the target exists must not drop the request.
        PushInitialSnapshot(manager, CreateView(new[] { "first" }, focusedKey: null));
        PushInitialSnapshot(manager, CreateView(new[] { "first" }, focusedKey: null));
        manager.CurrentFocusKey.ShouldBe("first");

        PushInitialSnapshot(manager, CreateView(new[] { "first", "later" }, focusedKey: null));

        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);
        manager.CurrentFocusKey.ShouldBe("later");
    }

    [Fact]
    public async Task FocusAsync_TargetNotYetRendered_SurvivesSnapshotWithoutFocusables()
    {
        var manager = new FocusManager();
        var initial = CreateView(new[] { "first" }, focusedKey: null);

        using var context = ConsoleLiveDisplayContext.CreateForTesting(new TestCanvas(), initial, new VdomDiffService());
        using var session = manager.BeginSession(context, initial, CancellationToken.None);
        await session.InitializationTask;

        (await manager.FocusAsync("later", CancellationToken.None)).ShouldBeFalse();
        PushInitialSnapshot(manager, CreateView(Array.Empty<string>(), focusedKey: null));
        PushInitialSnapshot(manager, CreateView(new[] { "first", "later" }, focusedKey: null));

        manager.CurrentFocusKey.ShouldBe("later");
    }

    [Fact]
    public async Task FocusAsync_TargetNotYetRendered_IsCancelledByTabNavigation()
    {
        var manager = new FocusManager();
        var initial = CreateView(new[] { "first", "second" }, focusedKey: null);

        using var context = ConsoleLiveDisplayContext.CreateForTesting(
            new TestCanvas(),
            initial,
            new VdomDiffService());
        using var session = manager.BeginSession(context, initial, CancellationToken.None);
        await session.InitializationTask;

        PushInitialSnapshot(manager, initial);

        (await manager.FocusAsync("later", CancellationToken.None)).ShouldBeFalse();
        await manager.FocusNextAsync(session.Token);
        manager.CurrentFocusKey.ShouldBe("second");

        PushInitialSnapshot(manager, CreateView(new[] { "first", "second", "later" }, focusedKey: null));

        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);
        manager.CurrentFocusKey.ShouldBe("second");
    }

    [Fact]
    public async Task BeginSession_KeepsFocusRequestedWhileMounting()
    {
        var manager = new FocusManager();
        var view = CreateView(new[] { "first", "second" }, focusedKey: null);
        PushInitialSnapshot(manager, view);
        (await manager.FocusAsync("second", CancellationToken.None)).ShouldBeTrue();

        using var context = ConsoleLiveDisplayContext.CreateForTesting(new TestCanvas(), view, new VdomDiffService());
        using var session = manager.BeginSession(context, view, CancellationToken.None);
        await session.InitializationTask;

        manager.CurrentFocusKey.ShouldBe("second");
    }

    [Fact]
    public async Task BeginSession_KeepsPendingFocusForTargetNotYetRendered()
    {
        var manager = new FocusManager();
        (await manager.FocusAsync("later", CancellationToken.None)).ShouldBeFalse();

        var initial = CreateView(new[] { "first" }, focusedKey: null);
        using var context = ConsoleLiveDisplayContext.CreateForTesting(new TestCanvas(), initial, new VdomDiffService());
        using var session = manager.BeginSession(context, initial, CancellationToken.None);
        await session.InitializationTask;
        manager.CurrentFocusKey.ShouldBe("first");

        PushInitialSnapshot(manager, CreateView(new[] { "first", "later" }, focusedKey: null));

        await Task.Delay(100, Xunit.TestContext.Current.CancellationToken);
        manager.CurrentFocusKey.ShouldBe("later");
    }

    // The order AppHost and HeadlessTerminal start in: mount, begin the session with the mounted view, then subscribe.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task BeginSession_AppliesFocusRequestForTargetRenderedAfterFirstFrame(bool renderedWhileMounting, bool requestedBeforeSession)
    {
        using var renderer = TestHelpers.CreateTestRenderer();
        var host = new LateTargetHost(renderedWhileMounting);
        var manager = new FocusManager();

        var initialView = ConsoleViewResult.FromSnapshot(
            await renderer.MountComponentAsync(host, ParameterView.Empty, Xunit.TestContext.Current.CancellationToken));
        if (!renderedWhileMounting)
        {
            await renderer.Dispatcher.InvokeAsync(host.ShowTarget);
        }

        if (requestedBeforeSession)
        {
            await manager.FocusAsync(LateTargetHost.TargetKey, CancellationToken.None);
        }

        using var context = ConsoleLiveDisplayContext.CreateForTesting(new TestCanvas(), initialView, new VdomDiffService());
        using var session = manager.BeginSession(context, initialView, CancellationToken.None);
        using var subscription = renderer.Subscribe(manager);
        await session.InitializationTask;
        if (!requestedBeforeSession)
        {
            await manager.FocusAsync(LateTargetHost.TargetKey, CancellationToken.None);
        }

        await WaitForFocusKeyAsync(manager, LateTargetHost.TargetKey);
    }

    [Fact]
    public async Task BeginSession_ManagerReusedWithNewRenderer_FollowsTheNewRenderer()
    {
        var manager = new FocusManager();
        using (var first = TestHelpers.CreateTestRenderer())
        {
            await StartAsync(first, new LateTargetHost(showWhileMounting: false), manager, () =>
            {
                manager.CurrentFocusKey.ShouldNotBeNull();
                return Task.CompletedTask;
            });
        }

        using var second = TestHelpers.CreateTestRenderer();
        var host = new LateTargetHost(showWhileMounting: false);
        await StartAsync(second, host, manager, async () =>
        {
            await second.Dispatcher.InvokeAsync(host.ShowTarget);
            await manager.FocusAsync(LateTargetHost.TargetKey, CancellationToken.None);
            await WaitForFocusKeyAsync(manager, LateTargetHost.TargetKey);
        });
    }

    private static async Task StartAsync(ConsoleRenderer renderer, IComponent host, FocusManager manager, Func<Task> body)
    {
        var view = ConsoleViewResult.FromSnapshot(
            await renderer.MountComponentAsync(host, ParameterView.Empty, Xunit.TestContext.Current.CancellationToken));
        using var context = ConsoleLiveDisplayContext.CreateForTesting(new TestCanvas(), view, new VdomDiffService());
        using var session = manager.BeginSession(context, view, CancellationToken.None);
        using var subscription = renderer.Subscribe(manager);
        await session.InitializationTask;
        await body();
    }

    // Notifications reach observers off the render thread: wait for the expected focus rather than assert at once.
    private static async Task WaitForFocusKeyAsync(FocusManager manager, string key)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (manager.CurrentFocusKey != key && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10, Xunit.TestContext.Current.CancellationToken);
        }

        manager.CurrentFocusKey.ShouldBe(key);
    }

    [Fact]
    public async Task FocusChange_PreviousTargetRerendered_FocusOutReachesItsNewHandler()
    {
        var dispatcher = new TestFocusEventDispatcher();
        var manager = new FocusManager(dispatcher);
        var view = CreateInputsView(firstIdBase: 1UL);
        dispatcher.RenderedRoot = view.VdomRoot;

        using var context = ConsoleLiveDisplayContext.CreateForTesting(new TestCanvas(), view, new VdomDiffService());
        using var session = manager.BeginSession(context, view, CancellationToken.None);
        await session.InitializationTask;
        PushInitialSnapshot(manager, view);
        manager.CurrentFocusKey.ShouldBe("first");

        // "first" re-renders (new handler ids) before FocusManager sees that render.
        dispatcher.RenderedRoot = CreateInputsView(firstIdBase: 11UL).VdomRoot;
        (await manager.FocusAsync("second", CancellationToken.None)).ShouldBeTrue();

        dispatcher.Events.ShouldContain(("focusout", 13UL));
        dispatcher.Events.ShouldContain(("focus", 4UL));
        dispatcher.Events.ShouldNotContain(("focusout", 3UL));
    }

    [Fact]
    public async Task FocusEvent_ReachingTheDispatcherAfterFocusMovedOn_IsDropped()
    {
        var dispatcher = new TestFocusEventDispatcher { Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        var manager = new FocusManager(dispatcher);
        var view = CreateInputsView(firstIdBase: 1UL);
        dispatcher.RenderedRoot = view.VdomRoot;

        using var context = ConsoleLiveDisplayContext.CreateForTesting(new TestCanvas(), view, new VdomDiffService());
        using var session = manager.BeginSession(context, view, CancellationToken.None);

        // "first" takes focus, but its focus events wait for the busy dispatcher; meanwhile focus moves on,
        // like a page focusing its table after loading.
        PushInitialSnapshot(manager, view);
        var focusSecond = manager.FocusAsync("second", CancellationToken.None);
        dispatcher.Gate.SetResult();
        (await focusSecond).ShouldBeTrue();
        await session.InitializationTask;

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
        var view = CreateInputsView(firstIdBase: 1UL);
        dispatcher.RenderedRoot = view.VdomRoot;

        using var context = ConsoleLiveDisplayContext.CreateForTesting(new TestCanvas(), view, new VdomDiffService());
        using var session = manager.BeginSession(context, view, CancellationToken.None);
        await session.InitializationTask;
        PushInitialSnapshot(manager, view);
        dispatcher.Events.Clear();

        // Both inputs are gone from the current render; FocusManager has not seen that render yet.
        dispatcher.RenderedRoot = VNode.CreateElement("div");
        (await manager.FocusAsync("second", CancellationToken.None)).ShouldBeTrue();

        manager.CurrentFocusKey.ShouldBe("second");
        dispatcher.Events.ShouldBeEmpty();
    }

    [Fact]
    public void OlderSnapshot_ArrivingAfterANewerOne_IsIgnored()
    {
        var manager = new FocusManager(new TestFocusEventDispatcher());
        var newer = CreateInputsView(firstIdBase: 10UL);
        var older = CreateInputsView(firstIdBase: 1UL);
        older.VdomRoot!.Children[0].SetKey("other");
        older.VdomRoot.Children[1].SetKey("another");

        PushSnapshot(manager, ToSnapshot(newer, sequence: 5));
        manager.CurrentFocusKey.ShouldBe("first");

        // A replay racing a delivery can hand over a render that is already out of date.
        PushSnapshot(manager, ToSnapshot(older, sequence: 4));

        manager.CurrentFocusKey.ShouldBe("first");
        manager.SnapshotSequence.ShouldBe(5);
    }

    private static ConsoleRenderer.RenderSnapshot ToSnapshot(ConsoleViewResult view, long sequence)
        => new ConsoleRenderer.RenderSnapshot(view.VdomRoot, view.Source, view.AnimatedRenderables) with { Sequence = sequence };

    private static ConsoleViewResult CreateInputsView(ulong firstIdBase)
    {
        var first = VNode.CreateElement("input");
        first.SetKey("first");
        first.SetEvent("onfocus", firstIdBase);
        first.SetEvent("onfocusin", firstIdBase + 1);
        first.SetEvent("onfocusout", firstIdBase + 2);

        var second = VNode.CreateElement("input");
        second.SetKey("second");
        second.SetEvent("onfocus", 4UL);
        second.SetEvent("onfocusin", 5UL);
        second.SetEvent("onfocusout", 6UL);

        var root = VNode.CreateElement("div");
        root.AddChild(first);
        root.AddChild(second);
        return ConsoleViewResult.Create("focus", root, TestFrames.Of(new FakeRenderable("focus")), Array.Empty<IAnimatedConsoleRenderable>());
    }

    private static void PushInitialSnapshot(FocusManager manager, ConsoleViewResult view)
    {
        if (view.VdomRoot is null)
        {
            return;
        }

        var snapshot = new ConsoleRenderer.RenderSnapshot(view.VdomRoot, view.Source, view.AnimatedRenderables);
        ((IObserver<ConsoleRenderer.RenderSnapshot>)manager).OnNext(snapshot);
    }

    private static void PushSnapshot(FocusManager manager, ConsoleRenderer.RenderSnapshot snapshot)
    {
        ((IObserver<ConsoleRenderer.RenderSnapshot>)manager).OnNext(snapshot);
    }

    private static bool HasFocusableCount(VNode? node, int expectedCount)
    {
        if (node is null)
        {
            return false;
        }

        var count = 0;
        var stack = new Stack<VNode>();
        stack.Push(node);

        while (stack.Count > 0)
        {
            var current = stack.Pop();

            if (current.Kind == VNodeKind.Element && current.Attributes.ContainsKey("data-focusable"))
            {
                count++;
            }

            for (var i = current.Children.Count - 1; i >= 0; i--)
            {
                stack.Push(current.Children[i]);
            }
        }

        return count == expectedCount;
    }

    private static ConsoleViewResult CreateView(IReadOnlyList<string> keys, string? focusedKey)
    {
        var children = new List<VNode>(keys.Count);
        foreach (var key in keys)
        {
            var element = VNode.CreateElement("span");
            element.SetAttribute("data-focusable", "true");
            element.SetKey(key);
            element.SetAttribute("data-text", "true");

            if (string.Equals(key, focusedKey, StringComparison.Ordinal))
            {
                element.SetAttribute("data-style", "yellow");
            }

            element.AddChild(VNode.CreateText(key));
            children.Add(element);
        }

        var root = VNode.CreateElement("div");
        root.SetAttribute("data-rows", "true");
        foreach (var child in children)
        {
            root.AddChild(child);
        }

        var html = focusedKey ?? "none";
        var source = TestFrames.Of(new FakeRenderable(html));
        return ConsoleViewResult.Create(html, root, source, Array.Empty<IAnimatedConsoleRenderable>());
    }

    private sealed class TestCanvas : ConsoleLiveDisplayContext.ILiveDisplayCanvas
    {
        public void UpdateTarget(FrameSource? source)
        {
        }

        public void Refresh()
        {
            Refreshed?.Invoke();
        }

        public Task WhenIdleAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public event Action? Refreshed;
    }

    private sealed class FakeRenderable : IRenderable
    {
        private readonly string _content;

        public FakeRenderable(string content)
        {
            _content = content;
        }

        public Measurement Measure(RenderOptions options, int maxWidth)
            => new(0, maxWidth);

        public IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
            => new[] { new Segment(_content) };
    }

    private sealed class FakeComponent : IComponent
    {
        public void Attach(RenderHandle renderHandle)
        {
        }

        public Task SetParametersAsync(ParameterView parameters)
            => Task.CompletedTask;
    }

    private sealed class TestFocusEventDispatcher : IFocusEventDispatcher
    {
        public List<(string EventType, ulong HandlerId)> Events { get; } = new();

        /// <summary>The root of the renderer's current render: handler ids are resolved from it, as the renderer does.</summary>
        public VNode? RenderedRoot { get; set; }

        /// <summary>When set, every dispatch waits for it before resolving, like a busy renderer dispatcher.</summary>
        public TaskCompletionSource? Gate { get; init; }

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

            var type = eventArgs switch
            {
                FocusEventArgs focus => focus.Type ?? string.Empty,
                _ => eventArgs.GetType().Name,
            };

            lock (Events)
            {
                Events.Add((type, handlerId));
            }

            return true;
        }
    }

    private sealed class SnapshotObserver(Action<ConsoleRenderer.RenderSnapshot> onNext) : IObserver<ConsoleRenderer.RenderSnapshot>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(ConsoleRenderer.RenderSnapshot value)
            => onNext(value);
    }

    private sealed class KeyedConditionalHost : ComponentBase
    {
        [Parameter]
        public bool ShowSecond { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "div");

            builder.OpenComponent<FocusableLeaf>(1);
            builder.AddAttribute(2, nameof(FocusableLeaf.Label), "first");
            builder.CloseComponent();

            if (ShowSecond)
            {
                builder.OpenComponent<FocusableLeaf>(3);
                builder.SetKey("test");
                builder.AddAttribute(4, nameof(FocusableLeaf.Label), "second");
                builder.CloseComponent();
            }

            builder.CloseElement();
        }
    }

    private sealed class LateTargetHost(bool showWhileMounting) : ComponentBase
    {
        public const string TargetKey = "late";

        private bool _showTarget;

        public void ShowTarget()
        {
            _showTarget = true;
            StateHasChanged();
        }

        protected override async Task OnInitializedAsync()
        {
            if (showWhileMounting)
            {
                await Task.Yield();
                _showTarget = true;
            }
        }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "div");

            builder.OpenComponent<FocusableLeaf>(1);
            builder.AddAttribute(2, nameof(FocusableLeaf.Label), "first");
            builder.CloseComponent();

            if (_showTarget)
            {
                builder.OpenComponent<FocusableLeaf>(3);
                builder.SetKey(TargetKey);
                builder.AddAttribute(4, nameof(FocusableLeaf.Label), "late");
                builder.CloseComponent();
            }

            builder.CloseElement();
        }
    }

    private sealed class FocusableLeaf : ComponentBase
    {
        [Parameter]
        public string Label { get; set; } = string.Empty;

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "data-focusable", "true");
            builder.AddContent(2, Label);
            builder.CloseElement();
        }
    }
}

