// Copyright (c) RazorConsole. All rights reserved.

namespace RazorConsole.Cli.Dev;

/// <summary>
/// What the dev console shows and does besides the runner's state.
/// </summary>
/// <param name="Name">The app's name.</param>
/// <param name="Session">The session's name.</param>
/// <param name="FollowsSize">Whether the app's terminal has the dev console's size.</param>
/// <param name="OpenUi">Opens the dev UI's address in a browser.</param>
/// <param name="ShowApp">Hands the terminal to the app.</param>
/// <param name="EscapeKey">The key that takes the terminal back.</param>
internal sealed record DevConsoleOptions(string Name, string Session, bool FollowsSize, Action<string> OpenUi, Action ShowApp, EscapeKey EscapeKey);
