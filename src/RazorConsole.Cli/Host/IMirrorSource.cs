// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Testing;

namespace RazorConsole.Cli.Host;

/// <summary>
/// A terminal that can be shown elsewhere: its screen, and the output that continues it.
/// </summary>
internal interface IMirrorSource
{
    /// <summary>
    /// The output, which a restart, or anything else that starts the screen over, replaces. <see langword="null"/> before
    /// there is a screen.
    /// </summary>
    OutputRing? Output { get; }

    (int Width, int Height) Size { get; }

    /// <summary>
    /// The screen now, with the position in <paramref name="output"/> that it shows.
    /// </summary>
    /// <param name="output">The output the position refers to.</param>
    /// <param name="snapshot">The screen, its modes and the position.</param>
    /// <returns>Whether the output after the position starts with a whole escape sequence.</returns>
    bool ReadSnapshot(OutputRing output, out PtyTerminalSnapshot snapshot);
}
