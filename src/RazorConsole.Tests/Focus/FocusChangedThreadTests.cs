// Copyright (c) RazorConsole. All rights reserved.

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using RazorConsole.Core.Focus;
using RazorConsole.Core.Input;
using RazorConsole.Core.Rendering;

namespace RazorConsole.Tests.Focus;

/// <summary>
/// The focus follows the renderer in step (issue #513), and <see cref="FocusManager.FocusChanged"/> runs on the
/// renderer's dispatcher, where component code runs, whichever thread moved the focus.
/// </summary>
public sealed class FocusChangedThreadTests : IAsyncDisposable
{
    private static readonly ConsoleKeyInfo Tab = new('\t', ConsoleKey.Tab, false, false, false);
    private static readonly ConsoleKeyInfo Enter = new('\r', ConsoleKey.Enter, false, false, false);

    private readonly ConsoleRenderer _renderer = TestHelpers.CreateTestRenderer();
    private readonly DismissBannerForm _form = new();
    private readonly List<(string Key, bool OnDispatcher)> _changes = [];
    private FocusManager _focus = null!;
    private KeyboardEventManager _keyboard = null!;
    private IDisposable? _tracking;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task FocusChanged_RunsOnTheDispatcher_WhateverMovedTheFocus()
    {
        await StartAsync();

        await Task.Run(() => _keyboard.HandleKeyAsync(Tab, Token), Token);
        await Task.Run(() => _focus.FocusAsync("dismiss", Token), Token);

        // Enter clicks "Dismiss banner", whose render removes it: the next Enter already goes to "Save".
        await _keyboard.HandleKeyAsync(Enter, Token);
        await _focus.WhenRenderFocusChangesDeliveredAsync();
        await _keyboard.HandleKeyAsync(Enter, Token);

        _form.Saved.ShouldBeTrue();
        Changes().ShouldBe([("dismiss", true), ("save", true), ("dismiss", true), ("save", true)]);
    }

    [Fact]
    public async Task FocusChanged_ThatTheFocusMovedPast_IsSkipped()
    {
        await StartAsync();

        // The dispatcher is busy while the focus moves twice: by the time it is free, "dismiss" is focused again, and
        // reporting "save" then would name an element that no longer has the focus.
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var blocking = Task.Run(() => _renderer.Dispatcher.InvokeAsync(() =>
        {
            started.Set();
            release.Wait(TimeSpan.FromSeconds(10));
        }), Token);
        started.Wait(TimeSpan.FromSeconds(10), Token).ShouldBeTrue();
        var moves = Task.WhenAll(_focus.FocusAsync("save", Token), _focus.FocusAsync("dismiss", Token));
        release.Set();
        await blocking;
        await moves;

        Changes().ShouldBe([("dismiss", true), ("dismiss", true)]);
    }

    public ValueTask DisposeAsync()
    {
        _tracking?.Dispose();
        ((IDisposable)_renderer).Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task StartAsync()
    {
        var dispatcher = new RendererEventDispatcher(_renderer);
        _focus = new FocusManager(dispatcher);
        _keyboard = new KeyboardEventManager(_focus, dispatcher);
        _focus.FocusChanged += (_, e) =>
        {
            lock (_changes)
            {
                _changes.Add((e.Key, _renderer.Dispatcher.CheckAccess()));
            }
        };

        await _renderer.MountComponentAsync(_form, ParameterView.Empty, Token);
        _tracking = await _renderer.TrackAsync(_focus);
        await _focus.WhenRenderFocusChangesDeliveredAsync();
    }

    private (string Key, bool OnDispatcher)[] Changes()
    {
        lock (_changes)
        {
            return [.. _changes];
        }
    }

    // [Dismiss banner] [Save]  --Enter on Dismiss-->  [Save]
    private sealed class DismissBannerForm : ComponentBase
    {
        private bool _dismissed;

        public bool Saved { get; private set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "div");
            if (!_dismissed)
            {
                Button(builder, 1, "dismiss", () => _dismissed = true);
            }

            Button(builder, 10, "save", () => Saved = true);
            builder.CloseElement();
        }

        private void Button(RenderTreeBuilder builder, int sequence, string key, Action onClick)
        {
            builder.OpenElement(sequence, "button");
            builder.SetKey(key);
            builder.AddAttribute(sequence + 1, "onclick", EventCallback.Factory.Create(this, onClick));
            builder.CloseElement();
        }
    }
}
