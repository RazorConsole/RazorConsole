// Copyright (c) RazorConsole. All rights reserved.

using System.Text.Json;
using RazorConsole.Cli.Host;
using RazorConsole.Cli.Operations;
using RazorConsole.Core.Diagnostics.Protocol;

namespace RazorConsole.Cli.Dev;

/// <summary>
/// Runs the session of one <c>dev</c> in the session host.
/// </summary>
/// <param name="connector">Finds or starts the host.</param>
/// <param name="start">What to start; its size is replaced by the one given to <see cref="StartAsync"/>.</param>
internal sealed class DevHost(HostConnector connector, StartParams start) : IDevHost
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RequestLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan AppTimeout = TimeSpan.FromSeconds(2);

    private readonly string _name = start.Name ?? throw new ArgumentException("The session needs a name.", nameof(start));

    public async Task<SessionInfo> StartAsync(int width, int height, CancellationToken cancellationToken)
    {
        var client = await connector.ConnectOrStartAsync(cancellationToken).ConfigureAwait(false);
        await using (client.ConfigureAwait(false))
        {
            var parameters = start with { Width = width, Height = height };
            var info = await client.RequestAsync(HostMethods.Start, parameters, HostJsonContext.Default.StartParams, HostJsonContext.Default.SessionInfo, RequestLimit, cancellationToken).ConfigureAwait(false);
            connector.Files.WriteCurrent(_name);
            return info;
        }
    }

    public Task<SessionInfo> RestartAsync(CancellationToken cancellationToken)
        => WithHostAsync(
            client => client.RequestAsync(HostMethods.Restart, new RestartParams(_name, start.TimeoutMs, NoBuild: true), HostJsonContext.Default.RestartParams, HostJsonContext.Default.SessionInfo, RequestLimit, cancellationToken),
            cancellationToken);

    public Task HaltAsync(CancellationToken cancellationToken)
        => WithHostAsync(
            client => client.RequestAsync(HostMethods.Halt, new SessionParams(_name), HostJsonContext.Default.SessionParams, HostJsonContext.Default.SessionInfo, RequestLimit, cancellationToken),
            cancellationToken);

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await WithHostAsync(
                client => client.RequestAsync(HostMethods.Stop, new StopParams(_name, (long)StopTimeout.TotalMilliseconds), HostJsonContext.Default.StopParams, HostJsonContext.Default.StopResult, RequestLimit, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        catch (DiagnosticsProtocolException ex) when (ex.Code == DiagnosticsErrorCodes.SessionNotFound)
        {
            // Someone else was faster.
        }

        connector.Files.ClearCurrent(_name);
    }

    public Task ResizeAsync(int width, int height, CancellationToken cancellationToken)
        => WithHostAsync(
            client => client.RequestAsync(HostMethods.Resize, new ResizeParams(_name, width, height), HostJsonContext.Default.ResizeParams, HostJsonContext.Default.ResizeResult, RequestLimit, cancellationToken),
            cancellationToken);

    public async Task<SessionInfo?> FindAsync(CancellationToken cancellationToken)
    {
        var client = await connector.ConnectExistingAsync(Patience, cancellationToken).ConfigureAwait(false);
        if (client is null)
        {
            return null;
        }

        await using (client.ConfigureAwait(false))
        {
            var list = await client.RequestAsync(HostMethods.List, new EmptyParams(), HostJsonContext.Default.EmptyParams, HostJsonContext.Default.ListResult, RequestLimit, cancellationToken).ConfigureAwait(false);
            return list.Sessions.FirstOrDefault(session => session.Name == _name) is { } info
                ? info with { Ui = list.Ui is { } ui ? $"{ui}#{_name}" : null }
                : null;
        }
    }

    public Task<ErrorsResult> ErrorsAsync(long since, CancellationToken cancellationToken)
        => WithHostAsync(
            async client =>
            {
                var query = JsonSerializer.SerializeToElement(new ErrorsParams(since), DiagnosticsJsonContext.Default.ErrorsParams);
                var parameters = new AppParams(_name, DiagnosticsAppMethods.Errors, query, (long)AppTimeout.TotalMilliseconds);
                var result = await client.RequestAsync(HostMethods.App, parameters, HostJsonContext.Default.AppParams, HostJsonContext.Default.JsonElement, RequestLimit, cancellationToken).ConfigureAwait(false);
                return result.Deserialize(DiagnosticsJsonContext.Default.ErrorsResult)
                    ?? throw new DiagnosticsProtocolException(DiagnosticsErrorCodes.Internal, "The app answered without a result.");
            },
            cancellationToken);

    private async Task<T> WithHostAsync<T>(Func<HostClient, Task<T>> request, CancellationToken cancellationToken)
    {
        var client = await connector.ConnectExistingAsync(Patience, cancellationToken).ConfigureAwait(false)
            ?? throw new DiagnosticsProtocolException(DiagnosticsErrorCodes.SessionNotFound, "The session host has stopped.");
        await using (client.ConfigureAwait(false))
        {
            return await request(client).ConfigureAwait(false);
        }
    }
}
