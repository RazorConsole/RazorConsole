// Copyright (c) RazorConsole. All rights reserved.

using Microsoft.AspNetCore.Components;
using RazorConsole.Core.Focus;
using RazorConsole.Core.Input;
using RazorConsole.Core.Rendering;
using DismissBannerForm = RazorConsole.Tests.Focus.FocusRenderSyncDemoTests.DismissBannerForm;

namespace RazorConsole.Tests.Focus;

/// <summary>
/// <see cref="FocusManager.FocusChanged"/> runs on the renderer's dispatcher, where component code runs, whichever
/// thread moved the focus.
/// </summary>
public sealed class FocusChangedThreadTests
{
    [Fact]
    public async Task FirstRender_RaisesFocusChanged_OnTheDispatcher()
    {
        await using var app = await App.StartAsync();

        app.Changes.ShouldBe([("dismiss", true)]);
    }

    [Fact]
    public async Task Tab_OnTheInputThread_RaisesFocusChanged_OnTheDispatcher()
    {
        await using var app = await App.StartAsync();

        await Task.Run(() => app.Keyboard.HandleKeyAsync(new ConsoleKeyInfo('\t', ConsoleKey.Tab, false, false, false), TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);

        app.Changes.ShouldBe([("dismiss", true), ("save", true)]);
    }

    [Fact]
    public async Task FocusAsync_FromABackgroundThread_RaisesFocusChanged_OnTheDispatcher()
    {
        await using var app = await App.StartAsync();

        (await Task.Run(() => app.Focus.FocusAsync("save", TestContext.Current.CancellationToken), TestContext.Current.CancellationToken)).ShouldBeTrue();

        app.Changes.ShouldBe([("dismiss", true), ("save", true)]);
    }

    [Fact]
    public async Task RenderThatRemovesTheFocusedElement_RaisesFocusChanged_OnTheDispatcher()
    {
        await using var app = await App.StartAsync();

        // Enter clicks "Dismiss banner", whose render removes it; the focus moves to "Save".
        await app.Keyboard.HandleKeyAsync(new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false), TestContext.Current.CancellationToken);
        await app.Focus.WhenRenderFocusChangesDeliveredAsync();

        app.Changes.ShouldBe([("dismiss", true), ("save", true)]);
    }

    [Fact]
    public async Task FocusChanged_ThatTheFocusMovedPast_IsSkipped()
    {
        await using var app = await App.StartAsync();

        // The dispatcher is busy while the focus moves twice: by the time it is free, "dismiss" is focused again, and
        // reporting "save" then would name an element that no longer has the focus.
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var blocking = Task.Run(() => app.Renderer.Dispatcher.InvokeAsync(() =>
        {
            started.Set();
            release.Wait(TimeSpan.FromSeconds(10));
        }), TestContext.Current.CancellationToken);
        started.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken).ShouldBeTrue();

        var toSave = app.Focus.FocusAsync("save", TestContext.Current.CancellationToken);
        var backToDismiss = app.Focus.FocusAsync("dismiss", TestContext.Current.CancellationToken);
        release.Set();
        await blocking;
        await Task.WhenAll(toSave, backToDismiss);

        app.Changes[^1].ShouldBe(("dismiss", true));
        app.Changes.ShouldNotContain(("save", true));
    }

    private sealed class App : IAsyncDisposable
    {
        private readonly List<(string Key, bool OnDispatcher)> _changes = [];
        private IDisposable? _tracking;

        private App(ConsoleRenderer renderer)
        {
            Renderer = renderer;
            var dispatcher = new RendererEventDispatcher(renderer);
            Focus = new FocusManager(dispatcher);
            Keyboard = new KeyboardEventManager(Focus, dispatcher);
            Focus.FocusChanged += (_, e) =>
            {
                lock (_changes)
                {
                    _changes.Add((e.Key, Renderer.Dispatcher.CheckAccess()));
                }
            };
        }

        public ConsoleRenderer Renderer { get; }

        public FocusManager Focus { get; }

        public KeyboardEventManager Keyboard { get; }

        public (string Key, bool OnDispatcher)[] Changes
        {
            get
            {
                lock (_changes)
                {
                    return [.. _changes];
                }
            }
        }

        public static async Task<App> StartAsync()
        {
            var app = new App(TestHelpers.CreateTestRenderer());
            await app.Renderer.MountComponentAsync(new DismissBannerForm(), ParameterView.Empty, TestContext.Current.CancellationToken);
            app._tracking = await app.Renderer.TrackAsync(app.Focus);
            await app.Focus.WhenRenderFocusChangesDeliveredAsync();
            return app;
        }

        public ValueTask DisposeAsync()
        {
            _tracking?.Dispose();
            ((IDisposable)Renderer).Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
