// Copyright (c) RazorConsole. All rights reserved.

namespace RazorConsole.Cli.Dev;

/// <summary>
/// What <see cref="DevRunner"/> needs for an app that <c>dotnet watch</c> runs, and for the way back when the app turns
/// out not to support that.
/// </summary>
/// <param name="Output">Reads what <c>dotnet watch</c> prints.</param>
/// <param name="Build">Builds the app without <c>dotnet watch</c>.</param>
/// <param name="WatchFiles">Starts reporting changed files to <see cref="DevRunner.Update"/>, which <c>dotnet watch</c> did
/// until then.</param>
internal sealed record DevHotReload(WatchOutput Output, Func<CancellationToken, Task<DevBuild>> Build, Action WatchFiles);
