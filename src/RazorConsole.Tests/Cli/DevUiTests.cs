// Copyright (c) RazorConsole. All rights reserved.

using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using RazorConsole.Cli.DevUi;
using RazorConsole.Cli.Host;
using RazorConsole.Cli.Operations;
using RazorConsole.Core.Diagnostics.Protocol;
using RazorConsole.Testing;
using RazorConsole.Testing.Vt;

namespace RazorConsole.Tests.Cli;

/// <summary>
/// The dev UI of an in-process session host: who may reach it, what a page may ask for, and the mirrored terminal of a
/// real PTY session.
/// </summary>
public sealed class DevUiTests : IAsyncDisposable
{
    private const int TestTimeoutMs = 60_000;

    private static readonly CliGlobalOptions Options = new(false, null, TimeSpan.FromSeconds(20));

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "rc-ui-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly InProcessLauncher _launcher = new(TimeSpan.FromMinutes(1), "1.0.0");
    private readonly HostOperations _operations;

    public DevUiTests()
    {
        _operations = new HostOperations(new HostConnector(new HostFiles(_directory), _launcher, "1.0.0"));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string AppPath => TestApps.PathOf("RazorConsole.Tests.PtyApp");

    public async ValueTask DisposeAsync()
    {
        await _launcher.StopAllAsync();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task Address_IsReportedAndStaysTheSame()
    {
        var url = await StartAsync("one");

        url.Fragment.ShouldBe("#one");
        (await StartAsync("two")).GetLeftPart(UriPartial.Query).ShouldBe(url.GetLeftPart(UriPartial.Query));
        foreach (CliRequest request in new CliRequest[] { new ListRequest(), new HostStatusRequest() })
        {
            var result = await _operations.ExecuteAsync(request, Options, Token);
            result.Data!.Value.GetProperty("ui").GetString().ShouldBe(url.GetLeftPart(UriPartial.Query));
            result.Text.ShouldNotBeNull().ShouldContain("dev UI: " + url.GetLeftPart(UriPartial.Query));
        }
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task NoUi_StartsNoServer()
    {
        Assert.SkipUnless(PtyTerminal.IsSupported, "PTY is not supported on this OS.");

        var result = await _operations.ExecuteAsync(Echo("one") with { NoUi = true }, Options, Token);

        result.Error.ShouldBeNull();
        result.Data!.Value.TryGetProperty("ui", out _).ShouldBeFalse();
        (await _operations.ExecuteAsync(new HostStatusRequest(), Options, Token)).Data!.Value.TryGetProperty("ui", out _).ShouldBeFalse();
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task Requests_NeedTheTokenAndALoopbackHost()
    {
        var url = await StartAsync("one");
        using var client = new HttpClient();

        // 501 in a build without the page's files.
        (await StatusAsync(client, url)).ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.NotImplemented);
        (await StatusAsync(client, new Uri(url, "/"))).ShouldBe(HttpStatusCode.Forbidden);
        (await StatusAsync(client, new Uri(url, "/?t=0123"))).ShouldBe(HttpStatusCode.Forbidden);
        (await StatusAsync(client, new Uri(url, "/missing.js"))).ShouldBe(HttpStatusCode.NotFound);

        // A name that someone else's DNS points at this machine.
        (await StatusAsync(client, url, host: $"evil.example:{url.Port}")).ShouldBe(HttpStatusCode.MisdirectedRequest);
    }

    [Theory(Timeout = TestTimeoutMs)]
    [InlineData("https://evil.example", true)]
    [InlineData(null, true)]
    [InlineData("own", false)]
    public async Task Sockets_NeedTheOwnOriginAndTheToken(string? origin, bool withToken)
    {
        var url = await StartAsync("one");
        using var socket = new ClientWebSocket();
        if (origin is not null)
        {
            socket.Options.SetRequestHeader("Origin", origin == "own" ? url.GetLeftPart(UriPartial.Authority) : origin);
        }

        var address = new UriBuilder(url) { Scheme = "ws", Path = "/rpc", Fragment = string.Empty };
        address.Query = withToken ? address.Query : string.Empty;

        await Should.ThrowAsync<WebSocketException>(() => socket.ConnectAsync(address.Uri, Token));
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task Page_CanListSessionsButNotStartPrograms()
    {
        var url = await StartAsync("one");
        using var socket = await ConnectAsync(url, "/rpc");

        await SendAsync(socket, """{"id":1,"method":"session.list","params":{}}""");
        using (var list = await ReceiveAsync(socket))
        {
            list.RootElement.GetProperty("id").GetInt32().ShouldBe(1);
            list.RootElement.GetProperty("result").GetProperty("sessions")[0].GetProperty("name").GetString().ShouldBe("one");
        }

        foreach (var method in new[] { HostMethods.Start, HostMethods.Shutdown, HostMethods.Record })
        {
            await SendAsync(socket, $$"""{ "id": 2, "method": "{{method}}", "params": { } }""");
            using var refused = await ReceiveAsync(socket);
            refused.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe(DiagnosticsErrorCodes.MethodNotFound);
        }

        await SendAsync(socket, """{"id":3,"method":"session.screenshot","params":{"session":"one"}}""");
        using var screenshot = await ReceiveAsync(socket);
        screenshot.RootElement.GetProperty("result").GetProperty("text").GetString().ShouldNotBeNull().ShouldContain("<svg");
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task Terminal_MirrorsTheScreenTakesInputAndFollowsTheSession()
    {
        var url = await StartAsync("one");
        using var socket = await ConnectAsync(url, "/terminal", "&session=one");
        var mirror = new MirroredTerminal(socket);

        await mirror.UntilAsync(terminal => Text(terminal).Contains("[h] ready", StringComparison.Ordinal));
        (mirror.Terminal.Width, mirror.Terminal.Height).ShouldBe((80, 12));

        await SendAsync(socket, "hello\r");
        await mirror.UntilAsync(terminal => Text(terminal).Contains("[h] got hello", StringComparison.Ordinal));

        (await _operations.ExecuteAsync(new ResizeRequest(60, 20), Options with { Session = "one" }, Token)).Error.ShouldBeNull();
        await mirror.UntilAsync(terminal => terminal is { Width: 60, Height: 20 });
        Text(mirror.Terminal).ShouldContain("[h] got hello");

        // The same connection shows the restarted app.
        (await _operations.ExecuteAsync(new RestartRequest("one"), Options, Token)).Error.ShouldBeNull();
        await mirror.UntilAsync(terminal => Text(terminal).Contains("[h] ready", StringComparison.Ordinal) && !Text(terminal).Contains("hello", StringComparison.Ordinal));

        // Ctrl+C goes to the app, which exits; its last screen stays.
        await SendAsync(socket, "\u0003");
        var exit = await _operations.ExecuteAsync(new WaitRequest(new WaitCondition(WaitConditionKind.Exit)), Options with { Session = "one" }, Token);
        exit.Data!.Value.GetProperty("exitCode").GetInt32().ShouldBe(42);

        (await _operations.ExecuteAsync(new StopRequest("one", TimeSpan.FromSeconds(5)), Options, Token)).Error.ShouldBeNull();
        await mirror.UntilEndedAsync();
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task Page_AttachesToARunningAppAndUsesItsTerminal()
    {
        Assert.SkipUnless(PtyTerminal.IsSupported, "PTY is not supported on this OS.");
        var url = await StartAsync(Echo("app") with { Arguments = ["app"] });
        using var rpc = await ConnectAsync(url, "/rpc");
        (await _operations.ExecuteAsync(new TreeRequest(null, 1, false, false), Options with { Session = "app" }, Token)).Error.ShouldBeNull();

        // The app runs in a session already; attaching to it too shows what an app in some other terminal looks like.
        await SendAsync(rpc, """{"id":1,"method":"host.apps","params":{"check":true}}""");
        int pid;
        using (var apps = await ReceiveAsync(rpc))
        {
            var app = apps.RootElement.GetProperty("result").GetProperty("apps").EnumerateArray().ShouldHaveSingleItem();
            app.GetProperty("name").GetString().ShouldBe("RazorConsole.Tests.PtyApp");
            app.GetProperty("session").GetString().ShouldBe("app");
            app.GetProperty("answers").GetBoolean().ShouldBeTrue();
            pid = app.GetProperty("pid").GetInt32();
        }

        await SendAsync(rpc, $$"""{ "id": 2, "method": "session.attach", "params": { "pid": {{pid}}, "name": "live", "timeoutMs": 5000 } }""");
        using (var attached = await ReceiveAsync(rpc))
        {
            attached.RootElement.GetProperty("result").GetProperty("name").GetString().ShouldBe("live");
        }

        using var socket = await ConnectAsync(url, "/terminal", "&session=live");
        var mirror = new MirroredTerminal(socket);
        await mirror.UntilAsync(terminal => Text(terminal).Contains("App layer view", StringComparison.Ordinal));
        (mirror.Terminal.Width, mirror.Terminal.Height).ShouldBe((80, 12));
        mirror.Terminal.MouseTracking.HasFlag(TerminalMouseTracking.AnyEvent).ShouldBeTrue();

        // A click on the mirrored button, as xterm.js reports it.
        var lines = Text(mirror.Terminal).Split('\n');
        var row = Array.FindIndex(lines, static line => line.Contains("Save", StringComparison.Ordinal));
        var cell = $"{lines[row].IndexOf("Save", StringComparison.Ordinal) + 1};{row + 1}";
        await SendAsync(socket, $"\u001b[<0;{cell}M\u001b[<0;{cell}m");
        await mirror.UntilAsync(terminal => Text(terminal).Contains("clicked: 1", StringComparison.Ordinal));
        var events = await _operations.ExecuteAsync(new EventsRequest(null, false), Options with { Session = "live" }, Token);
        events.Data!.Value.GetProperty("events").EnumerateArray().ShouldContain(static entry => entry.GetProperty("source").GetString() == "browser");

        // The page sizes the app that the host started; the attached session follows, and has no size of its own to set.
        await SendAsync(rpc, """{ "id": 3, "method": "session.resize", "params": { "session": "app", "width": 60, "height": 20 } }""");
        using (var resized = await ReceiveAsync(rpc))
        {
            resized.RootElement.GetProperty("result").GetProperty("width").GetInt32().ShouldBe(60);
        }

        await mirror.UntilAsync(terminal => terminal is { Width: 60, Height: 20 } && Text(terminal).Contains("clicked: 1", StringComparison.Ordinal));

        (await _operations.ExecuteAsync(new DetachRequest("live"), Options, Token)).Error.ShouldBeNull();
        await mirror.UntilEndedAsync();

        // Detaching from an app that the host started would end it, so it is refused and the app goes on.
        var refused = (await _operations.ExecuteAsync(new DetachRequest("app"), Options, Token)).Error.ShouldNotBeNull();
        refused.Code.ShouldBe(DiagnosticsErrorCodes.InvalidParams);
        refused.Message.ShouldContain("Use 'stop'");
        var screen = await _operations.ExecuteAsync(new ScreenRequest(ScreenFormat.Text, null), Options with { Session = "app" }, Token);
        screen.Error.ShouldBeNull();
    }

    [Fact]
    public void Draw_RestoresTheScreenAndItsModes()
    {
        var original = new VtEmulator(20, 5);
        original.Feed("\u001b[?1049h\u001b[?1h\u001b[?1003h\u001b[?1006h\u001b[?1004h\u001b[?2004h\u001b[?25l");
        original.Feed("\u001b[1;31mred\u001b[0m \u4f60\u597d\u001b[5;20HX\u001b[3;4H");
        var frame = original.CreateFrame(1, default);
        var copy = new VtEmulator(20, 5);

        copy.Feed(TerminalMirror.Draw(new PtyTerminalSnapshot(frame, original.ApplicationCursorKeys, original.FocusReporting, 0)));

        var copied = copy.CreateFrame(1, default);
        for (var y = 0; y < 5; y++)
        {
            for (var x = 0; x < 20; x++)
            {
                (x, y, copied[x, y].Text, copied[x, y].Style).ShouldBe((x, y, frame[x, y].Text, frame[x, y].Style));
            }
        }

        (copied.CursorX, copied.CursorY, copied.CursorVisible, copied.ActiveBuffer, copied.MouseTracking, copied.BracketedPaste)
            .ShouldBe((frame.CursorX, frame.CursorY, frame.CursorVisible, frame.ActiveBuffer, frame.MouseTracking, frame.BracketedPaste));
        copy.ApplicationCursorKeys.ShouldBeTrue();
        copy.FocusReporting.ShouldBeTrue();
    }

    private static StartRequest Echo(string name)
        => new(name, StartTargetKind.Dll, AppPath, ["echo", "h"], 80, 12, new Dictionary<string, string>(), null, StartRequest.DefaultTerminalType, false);

    // Starts a session and returns the address of its page.
    private Task<Uri> StartAsync(string name) => StartAsync(Echo(name));

    private async Task<Uri> StartAsync(StartRequest request)
    {
        Assert.SkipUnless(PtyTerminal.IsSupported, "PTY is not supported on this OS.");
        var start = await _operations.ExecuteAsync(request, Options, Token);
        start.Error.ShouldBeNull();
        return new Uri(start.Data!.Value.GetProperty("ui").GetString()!);
    }

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client, Uri url, string? host = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Host = host;
        using var response = await client.SendAsync(request, Token);
        return response.StatusCode;
    }

    private static async Task<ClientWebSocket> ConnectAsync(Uri url, string path, string query = "")
    {
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", url.GetLeftPart(UriPartial.Authority));
        var address = new UriBuilder(url) { Scheme = "ws", Path = path, Fragment = string.Empty };
        address.Query += query;
        await socket.ConnectAsync(address.Uri, Token);
        return socket;
    }

    private static Task SendAsync(WebSocket socket, string text)
        => socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, endOfMessage: true, Token);

    private static async Task<JsonDocument> ReceiveAsync(WebSocket socket)
        => JsonDocument.Parse((await DevUiServer.ReadTextAsync(socket, Token)).ShouldNotBeNull());

    private static string Text(VtEmulator terminal)
    {
        var frame = terminal.CreateFrame(1, default);
        return string.Join('\n', Enumerable.Range(0, frame.Height).Select(frame.GetLine));
    }

    // What the page does with a mirror, with the emulator in place of xterm.js.
    private sealed class MirroredTerminal(WebSocket socket)
    {
        public VtEmulator Terminal { get; private set; } = new(1, 1);

        public async Task UntilAsync(Func<VtEmulator, bool> condition)
        {
            while (!condition(Terminal))
            {
                (await NextAsync()).ShouldNotBe("ended");
            }
        }

        public async Task UntilEndedAsync()
        {
            while (await NextAsync() != "ended")
            {
            }
        }

        private async Task<string> NextAsync()
        {
            using var message = await ReceiveAsync(socket);
            var type = message.RootElement.GetProperty("type").GetString()!;
            if (type == "screen")
            {
                Terminal = new VtEmulator(message.RootElement.GetProperty("cols").GetInt32(), message.RootElement.GetProperty("rows").GetInt32());
            }

            if (message.RootElement.TryGetProperty("data", out var data))
            {
                Terminal.Feed(data.GetString()!);
            }

            return type;
        }
    }
}
