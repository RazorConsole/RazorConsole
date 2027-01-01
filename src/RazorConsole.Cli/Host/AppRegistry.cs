// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Core.Diagnostics.Protocol;

namespace RazorConsole.Cli.Host;

/// <param name="Check">Whether to connect to each app and see whether it answers.</param>
internal sealed record AppsParams(bool Check);

internal sealed record AppsResult(IReadOnlyList<RunningApp> Apps);

/// <summary>
/// A running app with a diagnostics endpoint.
/// </summary>
/// <param name="Pid">Its process id, for <c>attach</c>.</param>
/// <param name="Name">The name of its entry assembly.</param>
/// <param name="StartedAt">When its process started.</param>
/// <param name="CoreVersion">The version of RazorConsole.Core it uses.</param>
/// <param name="Directory">The directory it was started in.</param>
/// <param name="Session">The session that runs it or is attached to it.</param>
/// <param name="Answers">Whether its endpoint answered; not there when that was not checked.</param>
internal sealed record RunningApp(
    int Pid,
    string? Name,
    DateTimeOffset StartedAt,
    string CoreVersion,
    string? Directory = null,
    string? Session = null,
    bool? Answers = null);

/// <summary>
/// The apps that have registered a diagnostics endpoint in the state directory and still run.
/// </summary>
internal static class AppRegistry
{
    /// <param name="stateDirectory">The state directory.</param>
    /// <param name="sessionOf">The name of the session an app belongs to, if any.</param>
    /// <param name="check">Whether to connect to each app and see whether it answers.</param>
    /// <param name="cancellationToken">Cancels the checks.</param>
    /// <returns>The apps, the newest first.</returns>
    public static async Task<AppsResult> ListAsync(string stateDirectory, Func<DiagnosticsDiscoveryInfo, string?> sessionOf, bool check, CancellationToken cancellationToken)
    {
        var apps = await Task.WhenAll(AppPairing.Running(stateDirectory).Select(async info => new RunningApp(
            info.Pid,
            info.AppName,
            info.ProcessStartTime,
            info.CoreVersion,
            info.Directory,
            sessionOf(info),
            check ? await AnswersAsync(info, cancellationToken).ConfigureAwait(false) : null))).ConfigureAwait(false);
        return new AppsResult([.. apps.OrderByDescending(static app => app.StartedAt)]);
    }

    private static async Task<bool> AnswersAsync(DiagnosticsDiscoveryInfo info, CancellationToken cancellationToken)
    {
        try
        {
            var link = await AppLink.TryConnectAsync(info, HostFiles.ToolVersion, cancellationToken).ConfigureAwait(false);
            if (link is not null)
            {
                await link.DisposeAsync().ConfigureAwait(false);
            }

            return link is not null;
        }
        catch (DiagnosticsProtocolException)
        {
            // It speaks another protocol version, so this tool cannot attach to it.
            return false;
        }
    }
}
