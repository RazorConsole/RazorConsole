// Copyright (c) RazorConsole. All rights reserved.

namespace RazorConsole.Tests;

/// <summary>
/// The apps of this repository that tests start as processes of their own.
/// </summary>
internal static class TestApps
{
    /// <summary>
    /// An app in its own build output, built for the framework of the tests. The copy in the test output does not have
    /// to run: assemblies that the tests get from the ASP.NET Core framework are not copied there.
    /// </summary>
    public static string PathOf(string app)
    {
        // artifacts/bin/RazorConsole.Tests/<configuration>_<tfm>/ next to artifacts/bin/<app>/<configuration>_<tfm>/
        var testOutput = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var path = Path.Combine(testOutput.Parent?.Parent?.FullName ?? string.Empty, app, testOutput.Name, $"{app}.dll");
        return File.Exists(path) ? path : throw new InvalidOperationException($"'{path}' does not exist. Build the solution first.");
    }
}
