// Copyright (c) RazorConsole. All rights reserved.

namespace RazorConsole.Cli.Dev;

internal enum DevEventLevel
{
    Info,
    Success,
    Error,
}

/// <summary>
/// One entry of the dev console's log.
/// </summary>
/// <param name="Time">When it happened.</param>
/// <param name="Source">What it is about, such as <c>build</c> or <c>app</c>.</param>
/// <param name="Level">How it is colored.</param>
/// <param name="Message">What happened, in one line.</param>
/// <param name="Detail">More lines, such as compiler errors.</param>
internal sealed record DevEvent(DateTimeOffset Time, string Source, DevEventLevel Level, string Message, string? Detail = null);

internal enum DevState
{
    Building,
    Running,

    /// <summary>
    /// The app has exited, or could not be built or started.
    /// </summary>
    NotRunning,
}
