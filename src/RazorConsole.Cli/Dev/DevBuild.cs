// Copyright (c) RazorConsole. All rights reserved.

using System.Text.RegularExpressions;
using RazorConsole.Cli.Host;

namespace RazorConsole.Cli.Dev;

/// <summary>
/// The outcome of a build.
/// </summary>
/// <param name="Succeeded">Whether the app can be started.</param>
/// <param name="Output">The compiler errors, or the end of the output when there are none.</param>
internal sealed partial record DevBuild(bool Succeeded, string? Output = null)
{
    private const int MaxErrors = 10;

    public static async Task<DevBuild> RunAsync(string project, string? framework, string configuration, CancellationToken cancellationToken)
    {
        var (exitCode, output) = await PtySession.RunBuildAsync(project, framework, configuration, cancellationToken).ConfigureAwait(false);
        return exitCode == 0 ? new DevBuild(true) : new DevBuild(false, Errors(output, ProjectFramework.ProjectDirectory(project)));
    }

    /// <summary>
    /// Keeps the errors of a build's output, once each and with paths relative to the project.
    /// </summary>
    internal static string Errors(string output, string projectDirectory)
    {
        var errors = output.Split('\n')
            .Where(static line => ErrorLine().IsMatch(line))
            .Select(line => ProjectSuffix().Replace(line.Trim(), string.Empty).Replace(projectDirectory + Path.DirectorySeparatorChar, string.Empty, StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (errors.Count == 0)
        {
            return output.Trim();
        }

        var shown = errors.Take(MaxErrors);
        return string.Join('\n', errors.Count > MaxErrors ? shown.Append($"… and {errors.Count - MaxErrors} more") : shown);
    }

    // "Counter.razor(3,5): error CS0103: …" and "error NU1101: …", but not "0 Error(s)".
    [GeneratedRegex(@"(^|\s)error( \w+)?\s*:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ErrorLine();

    // MSBuild names the project after each message.
    [GeneratedRegex(@"\s*\[[^\[\]]*proj(::[^\[\]]*)?\]$", RegexOptions.CultureInvariant)]
    private static partial Regex ProjectSuffix();
}
