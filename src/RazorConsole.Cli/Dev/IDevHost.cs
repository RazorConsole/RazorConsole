// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Cli.Host;
using RazorConsole.Core.Diagnostics.Protocol;

namespace RazorConsole.Cli.Dev;

/// <summary>
/// The session host as <c>dev</c> uses it: one session that runs the app.
/// </summary>
internal interface IDevHost
{
    /// <summary>
    /// Starts the session at a terminal size.
    /// </summary>
    Task<SessionInfo> StartAsync(int width, int height, CancellationToken cancellationToken);

    /// <summary>
    /// Ends the app and starts it again in the same session, without building it.
    /// </summary>
    Task<SessionInfo> RestartAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Ends the app but keeps the session.
    /// </summary>
    Task HaltAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Ends the app and the session.
    /// </summary>
    Task StopAsync(CancellationToken cancellationToken);

    Task ResizeAsync(int width, int height, CancellationToken cancellationToken);

    /// <summary>
    /// The session as it is now, with the address of its dev UI, or <see langword="null"/> when it is gone.
    /// </summary>
    Task<SessionInfo?> FindAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The errors the app caught, from a position on. Throws <c>process_exited</c>, whose data says how the app ended,
    /// when it no longer runs.
    /// </summary>
    Task<ErrorsResult> ErrorsAsync(long since, CancellationToken cancellationToken);
}
