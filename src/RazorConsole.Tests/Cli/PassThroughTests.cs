// Copyright (c) RazorConsole. All rights reserved.

using System.Text;
using System.Threading.Channels;
using RazorConsole.Cli.Dev;
using RazorConsole.Cli.DevUi;
using RazorConsole.Core.Diagnostics.Protocol;

namespace RazorConsole.Tests.Cli;

/// <summary>
/// The app gets the real terminal: all of its input, and output that cannot disturb the user's shell.
/// </summary>
public sealed class PassThroughTests
{
    private const string E = "\u001b";
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("text \r\n你好")]
    [InlineData($"{E}[1;31mred{E}[0m{E}[10;5H{E}[2J")]
    [InlineData($"{E}[?25l{E}[?1003h{E}[?1006h{E}[?2004h{E}[?2026h")]
    [InlineData($"{E}]0;title\u0007{E}]8;;https://example.com{E}\\link")]
    [InlineData($"{E}]52;c;aGk=\u0007")]
    [InlineData($"{E}Pq#0image{E}\\")]
    [InlineData($"{E}(B{E}7{E}8{E}[22;0t")]
    public void Output_IsForwarded(string output) => Filter(output).ShouldBe((output, false));

    [Theory]
    [InlineData("[c")]
    [InlineData("[>c")]
    [InlineData("[0c")]
    [InlineData("[6n")]
    [InlineData("[?6n")]
    [InlineData("[?2026$p")]
    [InlineData("[>q")]
    [InlineData("[18t")]
    [InlineData("[?u")]
    [InlineData("[>1u")]
    [InlineData("[>4;2m")]
    [InlineData("[?9001h")]
    [InlineData("Z")]
    [InlineData("]11;?\u0007")]
    [InlineData("]52;c;?\u001b\\")]
    [InlineData("P$qm\u001b\\")]
    [InlineData("P+q544e\u001b\\")]
    public void QuestionsAndKeyboardProtocols_AreLeftOut(string sequence) => Filter($"a{E}{sequence}b").ShouldBe(("ab", false));

    [Theory]
    [InlineData("[?1049h", "")]
    [InlineData("[?1049l", "")]
    [InlineData("[?1049;25h", "[?25h")]
    [InlineData("c", "")]
    public void ScreenSwitches_AskForARedraw(string sequence, string kept)
        => Filter($"a{E}{sequence}b").ShouldBe((kept.Length == 0 ? "ab" : $"a{E}{kept}b", true));

    [Fact]
    public void SequencesMayBeSplitAnywhere()
    {
        const string Output = $"a{E}[1mb{E}[6nc{E}]11;?\u0007d{E}]0;t{E}\\e";
        for (var split = 1; split < Output.Length; split++)
        {
            var filter = new PassThroughFilter();
            (filter.Filter(Output[..split]).Text + filter.Filter(Output[split..]).Text).ShouldBe($"a{E}[1mbcd{E}]0;t{E}\\e");
        }
    }

    [Fact]
    public void LongStrings_AreNotHeld()
    {
        var output = $"{E}Pq{new string('x', 10_000)}{E}\\after{E}[6n";
        Filter(output).ShouldBe((output[..^4], false));
    }

    [Theory]
    [InlineData("ctrl+]", '\u001d', "Ctrl+]")]
    [InlineData("Ctrl+t", '\u0014', "Ctrl+T")]
    [InlineData("CTRL+\\", '\u001c', "Ctrl+\\")]
    public void EscapeKey_Parses(string text, char character, string name)
    {
        EscapeKey.TryParse(text, out var key).ShouldBeTrue();
        key.ShouldBe(new EscapeKey(character, name));
    }

    [Theory]
    [InlineData("ctrl+[")]
    [InlineData("ctrl+i")]
    [InlineData("ctrl+m")]
    [InlineData("alt+x")]
    [InlineData("x")]
    [InlineData("ctrl+")]
    public void EscapeKey_RefusesOtherKeys(string text) => EscapeKey.TryParse(text, out _).ShouldBeFalse();

    [Fact]
    public async Task Input_ReachesTheApp_UntilTheEscapeKey()
    {
        var (terminal, screen) = (new FakeTerminal(), new FakeScreen());
        var running = RunAsync(terminal, screen);

        terminal.Type("ab\u0003");
        await screen.UntilInputAsync("ab\u0003");
        terminal.Type("c\u001d");
        await running.WaitAsync(Limit, Token);

        await screen.UntilInputAsync("ab\u0003c");
    }

    [Fact]
    public async Task EscapeKeyTwice_GoesToTheAppOnce()
    {
        var (terminal, screen) = (new FakeTerminal(), new FakeScreen());
        var running = RunAsync(terminal, screen);

        terminal.Type("a\u001d\u001db");
        await screen.UntilInputAsync("a\u001db");
        terminal.Type("\u001d");
        terminal.Type("\u001dc");
        await screen.UntilInputAsync("a\u001db\u001dc");
        running.IsCompleted.ShouldBeFalse();

        terminal.Type("\u001dx");
        await running.WaitAsync(Limit, Token);
        screen.Input.ShouldBe("a\u001db\u001dc");
    }

    [Fact]
    public async Task Screen_IsDrawnWithoutAFullReset_AndTheShellGetsItsScreenBack()
    {
        var (terminal, screen) = (new FakeTerminal(), new FakeScreen());
        var running = RunAsync(terminal, screen);

        screen.Show("screen", $"{E}c{E}[?1049hhello");
        screen.Show("output", $"more{E}[?1049l");
        await screen.UntilRedrawAsync();
        terminal.Type("\u001d");
        await running.WaitAsync(Limit, Token);

        var written = terminal.Written;
        written.ShouldContain("hello");
        written.ShouldContain("more");
        written.ShouldNotContain($"{E}c");
        written.Split($"{E}[?1049h").Length.ShouldBe(2);
        written.Split($"{E}[?1049l").Length.ShouldBe(2);
        written.ShouldEndWith($"{E}[?1049l{E}[23;0t");
        terminal.Resized.ShouldBe([(80, 24)]);
    }

    [Fact]
    public async Task GoneHost_EndsIt_AndRestoresTheTerminal()
    {
        var (terminal, screen) = (new FakeTerminal(), new FakeScreen());
        var running = RunAsync(terminal, screen);

        screen.Fail(new DiagnosticsProtocolException(DiagnosticsErrorCodes.HostUnavailable, "gone"));
        await running.WaitAsync(Limit, Token);

        terminal.Written.ShouldEndWith($"{E}[?1049l{E}[23;0t");
    }

    private static (string, bool) Filter(string output) => new PassThroughFilter().Filter(output);

    private static Task RunAsync(FakeTerminal terminal, FakeScreen screen)
        => PassThrough.RunAsync(terminal, screen, EscapeKey.Default, (width, height) => terminal.Resized.Add((width, height)), Token);

    private sealed class FakeTerminal : IRawTerminal
    {
        private readonly Channel<string> _input = Channel.CreateUnbounded<string>();
        private readonly StringBuilder _written = new();

        public (int Width, int Height) Size => (80, 24);

        public List<(int, int)> Resized { get; } = [];

        public string Written
        {
            get
            {
                lock (_written)
                {
                    return _written.ToString();
                }
            }
        }

        public void Type(string text) => _input.Writer.TryWrite(text);

        public async Task<string?> ReadAsync(TimeSpan timeout, CancellationToken cancellationToken)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(timeout);
            try
            {
                return await _input.Reader.ReadAsync(limit.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return string.Empty;
            }
        }

        public void Write(string text)
        {
            lock (_written)
            {
                _written.Append(text);
            }
        }
    }

    private sealed class FakeScreen : IAppScreen
    {
        private readonly Channel<MirrorMessage> _messages = Channel.CreateUnbounded<MirrorMessage>();
        private readonly TaskCompletionSource _redrawn = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Channel<string> _sent = Channel.CreateUnbounded<string>();
        private bool _started;

        public string Input { get; private set; } = string.Empty;

        public void Show(string type, string data) => _messages.Writer.TryWrite(new MirrorMessage(type, 80, 24, data));

        public void Fail(Exception exception) => _messages.Writer.TryComplete(exception);

        public Task UntilRedrawAsync() => _redrawn.Task.WaitAsync(Limit, Token);

        public async Task UntilInputAsync(string input)
        {
            while (Input != input)
            {
                Input += await _sent.Reader.ReadAsync(Token).AsTask().WaitAsync(Limit, Token);
            }
        }

        public async Task<MirrorResult> NextAsync(MirrorState? after, CancellationToken cancellationToken)
        {
            if (after is null && _started)
            {
                _redrawn.TrySetResult();
            }

            _started = true;
            try
            {
                return new MirrorResult(new MirrorState(1, 80, 24, 0), await _messages.Reader.ReadAsync(cancellationToken));
            }
            catch (ChannelClosedException ex) when (ex.InnerException is { } inner)
            {
                throw inner;
            }
        }

        public Task SendAsync(string input, CancellationToken cancellationToken)
        {
            _sent.Writer.TryWrite(input);
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
