// Copyright (c) RazorConsole. All rights reserved.

using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using RazorConsole.Core.Diagnostics.Protocol;

namespace RazorConsole.Cli.DevUi;

/// <summary>
/// The dev UI: a page that shows the host's sessions, served on the loopback interface for as long as the host runs.
/// </summary>
/// <remarks>
/// <para>
/// A page can type into a developer's programs, so every request is checked. It must name a loopback address as its
/// host, which stops DNS rebinding; the page and its sockets need the token from the address; and a socket must come
/// from this page's own origin, because browsers let any site open one to localhost.
/// </para>
/// <para>
/// <c>/rpc</c> carries requests and answers in the host protocol's format. <c>/terminal?session=name</c> mirrors one
/// session's terminal (see <see cref="TerminalMirror"/>).
/// </para>
/// </remarks>
internal sealed class DevUiServer : IAsyncDisposable
{
    private const int BindAttempts = 5;
    private const int MaxMessageBytes = 1024 * 1024;
    private const string ContentSecurityPolicy =
        "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; "
        + "connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    private readonly IDevUiHost _host;
    private readonly CancellationTokenSource _stopping = new();
    private readonly byte[] _token;
    private readonly WebApplication _app;
    private readonly string[] _allowedHosts;

    private DevUiServer(IDevUiHost host, WebApplication app, string token, int port)
    {
        _host = host;
        _app = app;
        _token = Encoding.ASCII.GetBytes(token);
        Port = port;
        _allowedHosts = [$"127.0.0.1:{port}", $"localhost:{port}", $"[::1]:{port}"];
        Url = $"http://127.0.0.1:{port}/?t={token}";
    }

    public int Port { get; }

    /// <summary>
    /// The page's address with its token. It stays the same for as long as the host runs.
    /// </summary>
    public string Url { get; }

    /// <summary>
    /// The page's address, opened at <paramref name="session"/>.
    /// </summary>
    public string UrlOf(string session) => $"{Url}#{Uri.EscapeDataString(session)}";

    public static async Task<DevUiServer> StartAsync(IDevUiHost host)
    {
        for (var attempt = 1; ; attempt++)
        {
            var port = FreePort();
            var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
            builder.WebHost.UseKestrelCore().ConfigureKestrel(options =>
            {
                options.AddServerHeader = false;
                options.ListenLocalhost(port);
            });
            var app = builder.Build();
            var server = new DevUiServer(host, app, Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(), port);
            app.UseWebSockets();
            app.Run(server.HandleAsync);
            try
            {
                await app.StartAsync().ConfigureAwait(false);
                return server;
            }
            catch (IOException) when (attempt < BindAttempts)
            {
                // Another program took the port since it was picked.
                await app.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync().ConfigureAwait(false);
        await _app.DisposeAsync().ConfigureAwait(false);
        _stopping.Dispose();
    }

    // Kestrel cannot listen on both loopback addresses with a port that it picks itself.
    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private async Task HandleAsync(HttpContext context)
    {
        var request = context.Request;
        var response = context.Response;
        response.Headers.ContentSecurityPolicy = ContentSecurityPolicy;
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";

        if (!_allowedHosts.Contains(request.Host.Value, StringComparer.OrdinalIgnoreCase))
        {
            response.StatusCode = StatusCodes.Status421MisdirectedRequest;
            return;
        }

        if (!HttpMethods.IsGet(request.Method))
        {
            response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            return;
        }

        switch (request.Path.Value)
        {
            case "/":
                if (!HasToken(request))
                {
                    await WriteTextAsync(response, StatusCodes.Status403Forbidden, "This address needs its token. 'razorconsole host status' prints the whole address.").ConfigureAwait(false);
                    return;
                }

                // The page names its scripts, which change with every version of the tool.
                response.Headers.CacheControl = "no-store";
                await WriteAssetAsync(response, "index.html").ConfigureAwait(false);
                return;

            case "/rpc":
                await ServeSocketAsync(context, ServeRequestsAsync).ConfigureAwait(false);
                return;

            case "/terminal":
                var session = request.Query["session"].ToString();
                await ServeSocketAsync(context, (socket, token) => TerminalMirror.RunAsync(socket, () => _host.FindSession(session), token)).ConfigureAwait(false);
                return;

            default:
                await WriteAssetAsync(response, request.Path.Value!.TrimStart('/')).ConfigureAwait(false);
                return;
        }
    }

    private bool HasToken(HttpRequest request)
        => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(request.Query["t"].ToString()), _token);

    private static async Task WriteTextAsync(HttpResponse response, int status, string text)
    {
        response.StatusCode = status;
        response.ContentType = "text/plain; charset=utf-8";
        await response.WriteAsync(text).ConfigureAwait(false);
    }

    private static async Task WriteAssetAsync(HttpResponse response, string name)
    {
        if (DevUiAssets.Open(name) is not { } asset)
        {
            await (name == "index.html"
                ? WriteTextAsync(response, StatusCodes.Status501NotImplemented, "This build of razorconsole has no dev UI. Run 'npm ci' and 'npm run build:devui' in website/, then build the CLI again.")
                : WriteTextAsync(response, StatusCodes.Status404NotFound, "Not found.")).ConfigureAwait(false);
            return;
        }

        await using (asset.ConfigureAwait(false))
        {
            response.ContentType = DevUiAssets.ContentType(name);
            response.ContentLength = asset.Length;
            await asset.CopyToAsync(response.Body).ConfigureAwait(false);
        }
    }

    private async Task ServeSocketAsync(HttpContext context, Func<WebSocket, CancellationToken, Task> serve)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var ownOrigin = $"http://{context.Request.Host.Value}";
        if (!HasToken(context.Request) || !string.Equals(context.Request.Headers.Origin.ToString(), ownOrigin, StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        using var closed = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token, context.RequestAborted);
        using var socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
        try
        {
            await serve(socket, closed.Token).ConfigureAwait(false);
            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, closed.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException)
        {
            // The page is gone, or the host is stopping.
        }
        catch (Exception ex)
        {
            _host.Log("A dev UI connection failed and was closed.", ex);
        }
    }

    // Requests run at the same time: a panel must not wait for a restart that builds.
    private async Task ServeRequestsAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        using var closed = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var sending = new SemaphoreSlim(1, 1);
        var running = new List<Task>();
        try
        {
            while (await ReadTextAsync(socket, cancellationToken).ConfigureAwait(false) is { } text)
            {
                DiagnosticsMessage? request;
                try
                {
                    request = JsonSerializer.Deserialize(text, DiagnosticsJsonContext.Default.DiagnosticsMessage);
                }
                catch (JsonException)
                {
                    return;
                }

                if (request is not { IsRequest: true })
                {
                    return;
                }

                running.RemoveAll(static task => task.IsCompletedSuccessfully);
                running.Add(AnswerAsync(request));
            }
        }
        finally
        {
            await closed.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(running).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        async Task AnswerAsync(DiagnosticsMessage request)
        {
            var answer = await _host.RequestAsync(request, closed.Token).ConfigureAwait(false);
            var payload = JsonSerializer.SerializeToUtf8Bytes(answer, DiagnosticsJsonContext.Default.DiagnosticsMessage);
            await sending.WaitAsync(closed.Token).ConfigureAwait(false);
            try
            {
                await socket.SendAsync(payload, WebSocketMessageType.Text, endOfMessage: true, closed.Token).ConfigureAwait(false);
            }
            finally
            {
                sending.Release();
            }
        }
    }

    /// <summary>
    /// Reads one text message, or returns <see langword="null"/> when the page closed the socket or sent something else.
    /// </summary>
    internal static async Task<string?> ReadTextAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[4096];
        using var message = new MemoryStream();
        while (true)
        {
            var part = await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (part.MessageType != WebSocketMessageType.Text || message.Length + part.Count > MaxMessageBytes)
            {
                return null;
            }

            message.Write(buffer, 0, part.Count);
            if (part.EndOfMessage)
            {
                return Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
            }
        }
    }
}
