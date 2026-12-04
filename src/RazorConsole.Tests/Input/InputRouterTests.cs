// Copyright (c) RazorConsole. All rights reserved.

using Microsoft.AspNetCore.Components.Web;
using RazorConsole.Core;
using RazorConsole.Core.Controllers;
using RazorConsole.Core.Focus;
using RazorConsole.Core.Input;
using RazorConsole.Core.Rendering;
using RazorConsole.Core.Rendering.ComponentMarkup;
using RazorConsole.Core.Vdom;
using Spectre.Console;

namespace RazorConsole.Tests.Input;

public sealed class InputRouterTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ConsoleInput_GroupsKeysThatAreAvailableTogether()
    {
        var console = new QueuedConsole("hello\tx");

        var events = await ReadAsync(new ConsoleTerminalInput(console), console, count: 2);

        // A printable first key gathers the keys after it, up to and including the first one that is not printable.
        events[0].ShouldBeOfType<KeyBatchInputEvent>().Keys.Select(k => k.KeyChar).ShouldBe("hello\t".ToCharArray());
        events[1].ShouldBeOfType<KeyInputEvent>().Key.KeyChar.ShouldBe('x');
    }

    [Fact]
    public async Task ConsoleInput_PostsAKeyThatIsNotPrintableOnItsOwn()
    {
        var console = new QueuedConsole("\tab");

        var events = await ReadAsync(new ConsoleTerminalInput(console), console, count: 2);

        events[0].ShouldBeOfType<KeyInputEvent>().Key.Key.ShouldBe(ConsoleKey.Tab);
        events[1].ShouldBeOfType<KeyBatchInputEvent>().Keys.Select(k => k.KeyChar).ShouldBe(['a', 'b']);
    }

    [Fact]
    public async Task ConsoleInput_DecodesMouseReports_WhenTheConsoleDoesNotDecodeThem()
    {
        var options = new ConsoleAppOptions();
        options.ConsoleLiveDisplayOptions.EnableMouseEvents = true;
        var console = new QueuedConsole("\u001b[<0;3;2M");

        var events = await ReadAsync(new ConsoleTerminalInput(console, options), console, count: 1);

        var mouse = events.ShouldHaveSingleItem().ShouldBeOfType<MouseInputEvent>().Mouse;
        (mouse.Kind, mouse.X, mouse.Y).ShouldBe((TerminalMouseKind.Down, 2, 1));
    }

    [Fact]
    public async Task ConsoleInput_Ends_WhenTheConsoleGoesAway()
    {
        var console = Substitute.For<IConsoleInput>();
        console.KeyAvailable.Returns(_ => throw new IOException("The console was closed."));

        await new ConsoleTerminalInput(console).RunAsync(_ => { }, Token).WaitAsync(Token);
    }

    [Fact]
    public async Task Router_Stops_WhenTheTerminalInputEnds()
    {
        var router = new InputRouter(new KeyboardEventManager(new FocusManager(), Substitute.For<IKeyboardEventDispatcher>()));
        var input = new ManualInput();
        var loop = router.RunAsync(input, Token);
        await input.Started.WaitAsync(Token);

        input.End();
        await loop.WaitAsync(Token);

        var failure = await Should.ThrowAsync<InputUnavailableException>(() => router.Submit([new KeyInputEvent(new ConsoleKeyInfo('c', ConsoleKey.C, false, false, false))]).Completion);
        failure.Reason.ShouldBe(InputUnavailableReason.Stopped);
    }

    [Fact]
    public async Task Router_KeepsReadingTheConsole_AfterATransientFailure()
    {
        // WindowsConsoleInput throws Win32Exception when ReadConsoleInputW fails.
        var calls = 0;
        var readAfterFailure = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var console = Substitute.For<IConsoleInput>();
        console.KeyAvailable.Returns(_ => ++calls == 1 ? throw new System.ComponentModel.Win32Exception(5) : calls == 2);
        console.ReadKey(true).Returns(_ =>
        {
            readAfterFailure.TrySetResult();
            return new ConsoleKeyInfo('x', ConsoleKey.X, false, false, false);
        });
        var router = new InputRouter(new KeyboardEventManager(new FocusManager(), Substitute.For<IKeyboardEventDispatcher>()));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var loop = router.RunAsync(new ConsoleTerminalInput(console), stop.Token);

        await readAfterFailure.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        loop.IsCompleted.ShouldBeFalse();

        await stop.CancelAsync();
        await loop.WaitAsync(Token);
    }

    [Fact]
    public async Task Router_DispatchesTerminalAndSubmittedInput_InTheOrderItArrived()
    {
        await using var keys = await KeyRecorder.CreateAsync();
        var router = new InputRouter(keys.Manager);
        var input = new ManualInput();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var loop = router.RunAsync(input, stop.Token);
        await input.Started.WaitAsync(Token);

        // Hold the dispatcher on the first key so the rest queue up behind it.
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        keys.Hold = release.Task;
        input.Post(Key('a'));
        await keys.Held.WaitAsync(Token);
        var submitted = router.Submit([Key('b')]);
        input.Post(Key('c'));
        release.SetResult();

        await submitted.Completion.WaitAsync(Token);
        await keys.WaitForAsync(3);
        keys.Pressed.ShouldBe(["a", "b", "c"]);

        await stop.CancelAsync();
        await loop.WaitAsync(Token);
    }

    [Fact]
    public async Task Router_SkipsASubmissionWithdrawnBeforeItStarted()
    {
        await using var keys = await KeyRecorder.CreateAsync();
        var router = new InputRouter(keys.Manager);
        var withdrawn = router.Submit([Key('a')]);
        var kept = router.Submit([Key('b')]);

        withdrawn.TryCancel().ShouldBeTrue();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var loop = router.RunAsync(null, stop.Token);

        await kept.Completion.WaitAsync(Token);
        withdrawn.Completion.IsCanceled.ShouldBeTrue();
        keys.Pressed.ShouldBe(["b"]);

        await stop.CancelAsync();
        await loop.WaitAsync(Token);
    }

    [Fact]
    public async Task Router_KeepsRunning_AfterASubmissionFails()
    {
        await using var keys = await KeyRecorder.CreateAsync();
        var router = new InputRouter(keys.Manager);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var loop = router.RunAsync(null, stop.Token);

        var mouse = router.Submit([new MouseInputEvent(new TerminalMouseEvent(TerminalMouseKind.Down, 0, 0))]);
        var failure = await Should.ThrowAsync<InputUnavailableException>(() => mouse.Completion.WaitAsync(Token));
        failure.Reason.ShouldBe(InputUnavailableReason.MouseDisabled);

        await router.Submit([Key('a')]).Completion.WaitAsync(Token);
        keys.Pressed.ShouldBe(["a"]);
        loop.IsCompleted.ShouldBeFalse();

        await stop.CancelAsync();
        await loop.WaitAsync(Token);
    }

    [Fact]
    public async Task Router_DeliversInputSubmittedBeforeItStarted()
    {
        await using var keys = await KeyRecorder.CreateAsync();
        var router = new InputRouter(keys.Manager);
        var early = router.Submit([Key('a')]);
        early.Completion.IsCompleted.ShouldBeFalse();

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var loop = router.RunAsync(null, stop.Token);

        await early.Completion.WaitAsync(Token);
        keys.Pressed.ShouldBe(["a"]);

        await stop.CancelAsync();
        await loop.WaitAsync(Token);
    }

    private static KeyInputEvent Key(char c)
        => new(new ConsoleKeyInfo(c, ConsoleKey.A + (c - 'a'), false, false, false));

    private static async Task<List<TerminalInputEvent>> ReadAsync(ConsoleTerminalInput input, QueuedConsole console, int count)
    {
        var events = new List<TerminalInputEvent>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var reading = input.RunAsync(
            e =>
            {
                events.Add(e);
                if (events.Count == count)
                {
                    stop.Cancel();
                }
            },
            stop.Token);
        await reading.WaitAsync(TimeSpan.FromSeconds(10), Token);
        console.Remaining.ShouldBe(0);
        return events;
    }

    /// <summary>One focused element with a keydown handler; records the keys dispatched to it, in order.</summary>
    private sealed class KeyRecorder : IKeyboardEventDispatcher, IAsyncDisposable
    {
        private const ulong KeyDownHandler = 1;
        private readonly List<string> _pressed = [];
        private readonly TaskCompletionSource _held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly VNode _root;
        private ConsoleLiveDisplayContext? _context;
        private FocusManager.FocusSession? _session;

        private KeyRecorder()
        {
            var target = VNode.CreateElement("div");
            target.SetAttribute("data-focusable", "true");
            target.SetKey("target");
            target.SetEvent("onkeydown", KeyDownHandler);
            _root = VNode.CreateElement("div");
            _root.AddChild(target);
            Manager = new KeyboardEventManager(FocusManager, this);
        }

        public FocusManager FocusManager { get; } = new();

        public KeyboardEventManager Manager { get; }

        /// <summary>When set, the first key dispatched waits for it.</summary>
        public Task? Hold { get; set; }

        public Task Held => _held.Task;

        public IReadOnlyList<string> Pressed
        {
            get
            {
                lock (_pressed)
                {
                    return [.. _pressed];
                }
            }
        }

        public static async Task<KeyRecorder> CreateAsync()
        {
            var recorder = new KeyRecorder();
            var view = ConsoleViewResult.Create("<div></div>", recorder._root, TestFrames.Of(new Text("")), Array.Empty<IAnimatedConsoleRenderable>());
            recorder._context = ConsoleLiveDisplayContext.CreateForTesting(Substitute.For<ConsoleLiveDisplayContext.ILiveDisplayCanvas>(), view, new VdomDiffService());
            recorder._session = recorder.FocusManager.BeginSession(recorder._context, view, CancellationToken.None);
            ((IObserver<ConsoleRenderer.RenderSnapshot>)recorder.FocusManager).OnNext(
                new ConsoleRenderer.RenderSnapshot(view.VdomRoot, view.Source, view.AnimatedRenderables));
            await recorder._session.InitializationTask;
            recorder.FocusManager.CurrentFocusKey.ShouldBe("target");
            return recorder;
        }

        public async Task WaitForAsync(int count)
        {
            while (Pressed.Count < count)
            {
                await Task.Delay(10, Token);
            }
        }

        public async Task<bool> DispatchAsync(Func<VNode?, ulong?> resolveHandlerId, EventArgs eventArgs, CancellationToken cancellationToken)
        {
            if (resolveHandlerId(_root) != KeyDownHandler)
            {
                return false;
            }

            lock (_pressed)
            {
                _pressed.Add(((KeyboardEventArgs)eventArgs).Key);
            }

            if (Hold is { } hold && _held.TrySetResult())
            {
                await hold.WaitAsync(cancellationToken);
            }

            return true;
        }

        public ValueTask DisposeAsync()
        {
            _session?.Dispose();
            _context?.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class QueuedConsole(string keys) : IConsoleInput
    {
        private readonly Queue<char> _keys = new(keys);

        public int Remaining => _keys.Count;

        public bool KeyAvailable => _keys.Count > 0;

        public ConsoleKeyInfo ReadKey(bool intercept)
        {
            var c = _keys.Dequeue();
            var key = c switch
            {
                '\t' => ConsoleKey.Tab,
                '\u001b' => ConsoleKey.Escape,
                >= 'a' and <= 'z' => ConsoleKey.A + (c - 'a'),
                _ => ConsoleKey.NoName,
            };
            return new ConsoleKeyInfo(c, key, false, false, false);
        }
    }

    private sealed class ManualInput : ITerminalInput
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Action<TerminalInputEvent>? _post;

        public Task Started => _started.Task;

        public void Post(TerminalInputEvent inputEvent) => _post!(inputEvent);

        public void End() => _ended.TrySetResult();

        public async Task RunAsync(Action<TerminalInputEvent> post, CancellationToken cancellationToken)
        {
            _post = post;
            _started.TrySetResult();
            await _ended.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
