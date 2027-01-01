// Copyright (c) RazorConsole. All rights reserved.

namespace RazorConsole.Testing;

/// <summary>
/// A terminal's screen and modes at one position of its raw output.
/// </summary>
/// <param name="Frame">The screen.</param>
/// <param name="ApplicationCursorKeys">Whether the app asked for application cursor keys (DEC private mode 1).</param>
/// <param name="FocusReporting">Whether the app asked for focus events (DEC private mode 1004).</param>
/// <param name="Position">The position in the raw output that the screen shows.</param>
internal readonly record struct PtyTerminalSnapshot(PtyTerminalFrame Frame, bool ApplicationCursorKeys, bool FocusReporting, long Position);
