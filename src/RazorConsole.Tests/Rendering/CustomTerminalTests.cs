// Copyright (c) RazorConsole. All rights reserved.

using System.Threading.Channels;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RazorConsole.Core;
using RazorConsole.Core.Input;
using RazorConsole.Core.Rendering;

namespace RazorConsole.Tests.Rendering;

public sealed class CustomTerminalTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task ARegisteredTerminal_ShowsTheApp_TakesItsInput_AndLaysItOutForItsSize()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var terminal = new FakeTerminal(new TerminalSize(24, 3));
        using var host = Build(terminal);

        await host.StartAsync(cancellationToken);
        var first = await terminal.WaitForFrameAsync(frame => frame.ContainsText("keys: 0"), cancellationToken);
        first.Width.ShouldBe(24);

        terminal.Press('a');
        await terminal.WaitForFrameAsync(frame => frame.ContainsText("keys: 1"), cancellationToken);

        terminal.Resize(new TerminalSize(30, 3));
        await terminal.WaitForFrameAsync(frame => frame.Width == 30, cancellationToken);

        await host.StopAsync(cancellationToken);
        terminal.DisposeCount.ShouldBe(1);
    }

    [Fact]
    public void Components_GetTheActions_OfTheRegisteredTerminal()
    {
        var terminal = new FakeTerminal(new TerminalSize(24, 3));
        using var host = Build(terminal);

        host.Services.GetRequiredService<ITerminalActions>().ShouldBeSameAs(terminal.Actions);
    }

    [Fact]
    public void WithoutARegisteredTerminal_TheConsoleBackendIsUsed()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.UseRazorConsole<KeyCounter>();
        using var host = builder.Build();

        host.Services.GetRequiredService<ITerminal>().ShouldBeOfType<AnsiTerminal>();
    }

    private static IHost Build(FakeTerminal terminal)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.UseRazorConsole<KeyCounter>(app =>
        {
            app.Services.AddSingleton<ITerminal>(terminal);
            app.Services.Configure<ConsoleAppOptions>(options =>
            {
                options.EnableTerminalResizing = true;
                options.Diagnostics = RazorConsoleDiagnostics.Disabled;
            });
        });
        return builder.Build();
    }

    public sealed class KeyCounter : ComponentBase
    {
        private int _keys;

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "data-layout", "flex");
            builder.AddAttribute(2, "data-fill-width", "true");
            builder.AddAttribute(3, "data-focusable", "true");
            builder.AddAttribute(4, "data-focus-key", "counter");
            builder.AddAttribute(5, "data-input-managed", "true");
            builder.AddAttribute(6, "onkeydown", EventCallback.Factory.Create<KeyboardEventArgs>(this, () => _keys++));
            builder.AddContent(7, $"keys: {_keys}");
            builder.CloseElement();
        }
    }

    private sealed class FakeTerminal(TerminalSize size) : ITerminal, ITerminalInput
    {
        private readonly Channel<TerminalInputEvent> _input = Channel.CreateUnbounded<TerminalInputEvent>();
        private readonly object _sync = new();
        private readonly List<TerminalFrame> _frames = [];
        private TerminalSize _size = size;
        private int _disposeCount;

        public TerminalSize Size => _size;

        public event Action<TerminalSize>? Resized;

        public bool KeepsLastFrameAfterDispose => true;

        public ITerminalInput Input => this;

        public ITerminalActions Actions { get; } = Substitute.For<ITerminalActions>();

        public int DisposeCount => Volatile.Read(ref _disposeCount);

        public void Press(char key)
            => _input.Writer.TryWrite(new KeyInputEvent(new ConsoleKeyInfo(key, ConsoleKey.A, false, false, false)));

        public void Resize(TerminalSize size)
        {
            _size = size;
            Resized?.Invoke(size);
        }

        public ValueTask PresentAsync(TerminalFrame frame, CancellationToken cancellationToken = default)
        {
            lock (_sync)
            {
                _frames.Add(frame);
            }

            return ValueTask.CompletedTask;
        }

        public async Task RunAsync(Action<TerminalInputEvent> post, CancellationToken cancellationToken)
        {
            try
            {
                await foreach (var e in _input.Reader.ReadAllAsync(cancellationToken))
                {
                    post(e);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
        }

        public async Task<TerminalFrame> WaitForFrameAsync(Func<TerminalFrame, bool> match, CancellationToken cancellationToken)
        {
            var deadline = DateTime.UtcNow + Timeout;
            while (true)
            {
                lock (_sync)
                {
                    if (_frames.Count > 0 && match(_frames[^1]))
                    {
                        return _frames[^1];
                    }

                    if (DateTime.UtcNow > deadline)
                    {
                        throw new TimeoutException(
                            "No matching frame. Last frame:\n" + (_frames.Count > 0 ? _frames[^1].ToDiagnosticString() : "<none>"));
                    }
                }

                await Task.Delay(10, cancellationToken);
            }
        }

        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref _disposeCount);
            return ValueTask.CompletedTask;
        }
    }
}
