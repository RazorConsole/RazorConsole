// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Cli.DevUi;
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
    /// Ends a session that runs under <c>dotnet watch</c>. The next <see cref="StartAsync"/> gives the app a terminal.
    /// </summary>
    Task LeaveHotReloadAsync(CancellationToken cancellationToken);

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

    /// <summary>
    /// What <c>dotnet watch</c> and the app printed, from a position on.
    /// </summary>
    Task<OutputResult> OutputAsync(long since, CancellationToken cancellationToken);

    /// <summary>
    /// Opens the app's terminal, to show it somewhere else.
    /// </summary>
    Task<IAppScreen> OpenScreenAsync(CancellationToken cancellationToken);
}

/// <summary>
/// The terminal of the session's app.
/// </summary>
internal interface IAppScreen : IAsyncDisposable
{
    /// <summary>
    /// Waits a moment for what comes after <paramref name="after"/>, starting with the screen for <see langword="null"/>.
    /// </summary>
    Task<MirrorResult> NextAsync(MirrorState? after, CancellationToken cancellationToken);

    /// <summary>
    /// Sends terminal input to the app.
    /// </summary>
    Task SendAsync(string input, CancellationToken cancellationToken);
}
