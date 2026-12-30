// Copyright (c) RazorConsole. All rights reserved.

using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using RazorConsole.Cli.Host;
using RazorConsole.Cli.Operations;
using RazorConsole.Core;
using RazorConsole.Core.Diagnostics;
using RazorConsole.Core.Diagnostics.Protocol;
using RazorConsole.Core.Focus;
using RazorConsole.Core.Rendering;

namespace RazorConsole.Tests.Cli;

/// <summary>
/// Finding running apps, with this process as the app, and following an app that cannot report its frames.
/// </summary>
public sealed class AppRegistryTests : IAsyncDisposable
{
    private const int TestTimeoutMs = 30_000;

    private static readonly CliGlobalOptions Options = new(false, null, TimeSpan.FromSeconds(10));

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "rc-reg-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly InProcessLauncher _launcher = new(TimeSpan.FromMinutes(1), "1.0.0");
    private readonly HostOperations _operations;

    public AppRegistryTests()
    {
        _operations = new HostOperations(new HostConnector(new HostFiles(_directory), _launcher, "1.0.0"));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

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
    public async Task Apps_ListsRunningAppsWithTheirSession_AndStartsNoHost()
    {
        (await _operations.ExecuteAsync(new AppsRequest(), Options, Token)).Data!.Value.GetProperty("apps").GetArrayLength().ShouldBe(0);

        await using var service = new DiagnosticsEndpointService(
            new DiagnosticsState(),
            new FocusManager(),
            new ConsoleNavigationManager(),
            new ConsoleAppOptions(),
            NullLogger<DiagnosticsEndpointService>.Instance,
            new DiagnosticsEndpointSettings { StateDirectory = _directory });
        await service.StartAsync(Token);

        // Left over from an app that is gone.
        var own = DiagnosticsPaths.AppDiscoveryFile(_directory, Environment.ProcessId);
        var info = JsonSerializer.Deserialize(await File.ReadAllBytesAsync(own, Token), DiagnosticsJsonContext.Default.DiagnosticsDiscoveryInfo)!;
        var stale = info with { ProcessStartTime = info.ProcessStartTime.AddDays(-1) };
        await File.WriteAllBytesAsync(DiagnosticsPaths.AppDiscoveryFile(_directory, 1), JsonSerializer.SerializeToUtf8Bytes(stale, DiagnosticsJsonContext.Default.DiagnosticsDiscoveryInfo), Token);

        var app = await SingleAppAsync();
        app.GetProperty("pid").GetInt32().ShouldBe(Environment.ProcessId);
        app.GetProperty("directory").GetString().ShouldBe(Environment.CurrentDirectory);
        app.GetProperty("answers").GetBoolean().ShouldBeTrue();
        app.TryGetProperty("session", out _).ShouldBeFalse();
        (await _operations.ExecuteAsync(new HostStatusRequest(), Options, Token)).Data!.Value.GetProperty("running").GetBoolean().ShouldBeFalse();

        (await _operations.ExecuteAsync(new AttachRequest(Environment.ProcessId, "me", NoUi: true), Options, Token)).Error.ShouldBeNull();
        (await SingleAppAsync()).GetProperty("session").GetString().ShouldBe("me");
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task Display_OfAnAppThatCannotReportFrames_IsUnsupported()
    {
        DiagnosticsPaths.EnsureUserOnlyDirectory(_directory);
        var endpoint = DiagnosticsPaths.HostEndpoint(_directory);
        await using var listener = DiagnosticsTransport.Listen(endpoint);
        var app = AnswerHelloAsync(listener);
        await using var display = new AppDisplay(
            () => new DiagnosticsDiscoveryInfo(Environment.ProcessId, DateTimeOffset.UtcNow, DiagnosticsProtocol.Version, endpoint, "OldApp", "0.6.0"));

        display.Look();
        while (!display.IsUnsupported)
        {
            await Task.Delay(20, Token);
        }

        display.Output.ShouldBeNull();
        await app;
    }

    private static async Task AnswerHelloAsync(DiagnosticsListener listener)
    {
        await using var connection = new DiagnosticsConnection(await listener.AcceptAsync(Token));
        var id = (await connection.ReadAsync(Token)).ShouldNotBeNull().Id!.Value;
        var hello = new HelloResult(DiagnosticsProtocol.Version, "old", Environment.ProcessId, [DiagnosticsAppMethods.Screen]);
        await connection.WriteAsync(DiagnosticsMessage.Success(id, hello, DiagnosticsJsonContext.Default.HelloResult), Token);
        (await connection.ReadAsync(Token)).ShouldBeNull();
    }

    private async Task<JsonElement> SingleAppAsync()
    {
        var result = await _operations.ExecuteAsync(new AppsRequest(), Options, Token);
        result.Error.ShouldBeNull();
        result.Text.ShouldNotBeNull().ShouldContain($"{Environment.ProcessId} ");
        return result.Data!.Value.GetProperty("apps").EnumerateArray().ShouldHaveSingleItem();
    }
}
