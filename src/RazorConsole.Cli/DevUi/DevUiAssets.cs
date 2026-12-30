// Copyright (c) RazorConsole. All rights reserved.

namespace RazorConsole.Cli.DevUi;

/// <summary>
/// The page's files, embedded from <c>website/devui/dist</c>. A CLI built without them serves no page.
/// </summary>
internal static class DevUiAssets
{
    private const string Prefix = "RazorConsole.Cli.DevUi/";

    /// <param name="name">The path below the page's root, such as <c>assets/index.js</c>.</param>
    /// <returns>The file, or <see langword="null"/> when there is none.</returns>
    public static Stream? Open(string name) => typeof(DevUiAssets).Assembly.GetManifestResourceStream(Prefix + name);

    public static string ContentType(string name) => Path.GetExtension(name) switch
    {
        ".html" => "text/html; charset=utf-8",
        ".js" => "text/javascript; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".svg" => "image/svg+xml",
        _ => "application/octet-stream",
    };
}
