// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Cli.Host;
using RazorConsole.Core.Diagnostics.Protocol;

namespace RazorConsole.Cli.DevUi;

/// <summary>
/// What the dev UI needs from the session host.
/// </summary>
internal interface IDevUiHost
{
    /// <summary>
    /// Answers a request with the same method, parameters and result as the host's own endpoint.
    /// </summary>
    Task<DiagnosticsMessage> RequestAsync(DiagnosticsMessage request, CancellationToken cancellationToken);

    HostSession? FindSession(string name);

    void Log(string message, Exception exception);
}
