// Copyright (c) RazorConsole. All rights reserved.

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using RazorConsole.Core.Focus;
using RazorConsole.Core.Input;
using RazorConsole.Core.Rendering;

namespace RazorConsole.Tests.Focus;

/// <summary>
/// Demo for issue #513: the same key presses, with focus fed the old way (an observer, behind a slow frame consumer)
/// and the new way (tracked on the renderer's dispatcher). Observers are notified one after another on one loop, so a
/// consumer that takes its time with a frame holds the focus manager on the render before.
/// </summary>
public sealed class FocusRenderSyncDemoTests(ITestOutputHelper output)
{
    public enum Wiring
    {
        /// <summary>Before: the focus manager observes the renderer like any frame consumer.</summary>
        Observer,

        /// <summary>After: the focus manager is told about each render in the work item that records it.</summary>
        Tracked,
    }

    // [Add item] [Clear all]  --Enter on Add-->  [Add item] [New item] [Clear all]
    // The user presses Enter on "Add item", then Tab to reach the new item, then Enter to open it.
    [Theory]
    [InlineData(Wiring.Observer)]
    [InlineData(Wiring.Tracked)]
    public async Task EnterTabEnter_OnAnItemThatWasJustAdded(Wiring wiring)
    {
        await using var app = await DemoApp<AddItemForm>.StartAsync(wiring);
        app.Focus.CurrentFocusKey.ShouldBe("add");

        using (app.SlowFrameConsumer.Hold())
        {
            await app.PressAsync(ConsoleKey.Enter); // renders [New item] after [Add item]
            await app.PressAsync(ConsoleKey.Tab);
            var tabbedTo = app.Focus.CurrentFocusKey;
            await app.PressAsync(ConsoleKey.Enter);

            output.WriteLine($"{wiring}: Tab went to '{tabbedTo}', Enter clicked '{app.Component.Clicked}'.");

            if (wiring == Wiring.Observer)
            {
                // The focus manager still has [Add item] [Clear all]: Tab skips the new item and Enter clears everything.
                tabbedTo.ShouldBe("clear");
                app.Component.Clicked.ShouldBe("Clear all");
            }
            else
            {
                tabbedTo.ShouldBe("item");
                app.Component.Clicked.ShouldBe("New item");
            }
        }
    }

    // [Dismiss banner] [Save]  --Enter on Dismiss-->  [Save]
    // The user dismisses the banner, and presses Enter again to save.
    [Theory]
    [InlineData(Wiring.Observer)]
    [InlineData(Wiring.Tracked)]
    public async Task EnterEnter_AfterTheFocusedElementRemovedItself(Wiring wiring)
    {
        await using var app = await DemoApp<DismissBannerForm>.StartAsync(wiring);
        app.Focus.CurrentFocusKey.ShouldBe("dismiss");

        using (app.SlowFrameConsumer.Hold())
        {
            await app.PressAsync(ConsoleKey.Enter); // removes [Dismiss banner]
            var focusAfterDismiss = app.Focus.CurrentFocusKey;
            await app.PressAsync(ConsoleKey.Enter);

            output.WriteLine($"{wiring}: after the dismiss focus is on '{focusAfterDismiss}', second Enter saved: {app.Component.Saved}.");

            if (wiring == Wiring.Observer)
            {
                // Focus stays on an element the render already removed: the second Enter goes nowhere.
                focusAfterDismiss.ShouldBe("dismiss");
                app.Component.Saved.ShouldBeFalse();
            }
            else
            {
                focusAfterDismiss.ShouldBe("save");
                app.Component.Saved.ShouldBeTrue();
            }
        }
    }

    private sealed class DemoApp<TComponent> : IAsyncDisposable
        where TComponent : IComponent, new()
    {
        private readonly List<IDisposable> _subscriptions = [];

        private DemoApp(ConsoleRenderer renderer, FocusManager focus, KeyboardEventManager keyboard)
        {
            Renderer = renderer;
            Focus = focus;
            Keyboard = keyboard;
        }

        public ConsoleRenderer Renderer { get; }

        public FocusManager Focus { get; }

        public KeyboardEventManager Keyboard { get; }

        public SlowObserver SlowFrameConsumer { get; } = new();

        public TComponent Component { get; private set; } = default!;

        public static async Task<DemoApp<TComponent>> StartAsync(Wiring wiring)
        {
            var renderer = TestHelpers.CreateTestRenderer();
            var dispatcher = new RendererKeyboardEventDispatcher(renderer);
            var focus = new FocusManager(dispatcher);
            var app = new DemoApp<TComponent>(renderer, focus, new KeyboardEventManager(focus, dispatcher));

            var component = new TComponent();
            app.Component = component;
            await renderer.MountComponentAsync(component, ParameterView.Empty, TestContext.Current.CancellationToken);

            // A frame consumer subscribed ahead of focus, as the live display is in the app.
            app._subscriptions.Add(renderer.Subscribe(app.SlowFrameConsumer));
            app._subscriptions.Add(wiring == Wiring.Observer
                ? renderer.Subscribe(new FocusObserver(focus))
                : await renderer.TrackAsync(focus));

            return app;
        }

        public Task PressAsync(ConsoleKey key)
            => Keyboard.HandleKeyAsync(new ConsoleKeyInfo(key == ConsoleKey.Enter ? '\r' : '\t', key, false, false, false), TestContext.Current.CancellationToken);

        public ValueTask DisposeAsync()
        {
            SlowFrameConsumer.Release();
            foreach (var subscription in _subscriptions)
            {
                subscription.Dispose();
            }

            ((IDisposable)Renderer).Dispose();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>How the focus manager was fed before: as an observer, notified after the observers ahead of it.</summary>
    private sealed class FocusObserver(FocusManager focus) : IObserver<ConsoleRenderer.RenderSnapshot>
    {
        public void OnNext(ConsoleRenderer.RenderSnapshot value) => ((IRenderTracker)focus).OnRender(value);

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }
    }

    /// <summary>A frame consumer that, while held, takes its time with each frame (a slow paint, a capture).</summary>
    private sealed class SlowObserver : IObserver<ConsoleRenderer.RenderSnapshot>
    {
        private readonly ManualResetEventSlim _released = new(initialState: true);

        public IDisposable Hold()
        {
            _released.Reset();
            return new Releaser(this);
        }

        public void Release() => _released.Set();

        public void OnNext(ConsoleRenderer.RenderSnapshot value) => _released.Wait(TimeSpan.FromSeconds(10));

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        private sealed class Releaser(SlowObserver owner) : IDisposable
        {
            public void Dispose() => owner.Release();
        }
    }

    public sealed class AddItemForm : ComponentBase
    {
        private bool _added;

        public string? Clicked { get; private set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "div");
            Button(builder, 1, "add", "Add item", () => _added = true);
            if (_added)
            {
                Button(builder, 10, "item", "New item", () => Clicked = "New item");
            }

            Button(builder, 20, "clear", "Clear all", () => Clicked = "Clear all");
            builder.CloseElement();
        }

        private void Button(RenderTreeBuilder builder, int sequence, string key, string text, Action onClick)
        {
            builder.OpenElement(sequence, "button");
            builder.SetKey(key);
            builder.AddAttribute(sequence + 1, "onclick", EventCallback.Factory.Create(this, onClick));
            builder.AddContent(sequence + 2, text);
            builder.CloseElement();
        }
    }

    public sealed class DismissBannerForm : ComponentBase
    {
        private bool _dismissed;

        public bool Saved { get; private set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "div");
            if (!_dismissed)
            {
                builder.OpenElement(1, "button");
                builder.SetKey("dismiss");
                builder.AddAttribute(2, "onclick", EventCallback.Factory.Create(this, () => _dismissed = true));
                builder.AddContent(3, "Dismiss banner");
                builder.CloseElement();
            }

            builder.OpenElement(10, "button");
            builder.SetKey("save");
            builder.AddAttribute(11, "onclick", EventCallback.Factory.Create(this, () => Saved = true));
            builder.AddContent(12, "Save");
            builder.CloseElement();
            builder.CloseElement();
        }
    }
}
