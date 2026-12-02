// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Cli.Host;
using RazorConsole.Core.Diagnostics.Imaging;
using RazorConsole.Core.Diagnostics.Protocol;

namespace RazorConsole.Cli.Operations;

/// <summary>
/// The <c>data</c> of a screen read as an image: what was drawn, not the image itself.
/// </summary>
/// <param name="Format">The image format, <c>svg</c> or <c>png</c>.</param>
/// <param name="Width">Width of the screen part in cells.</param>
/// <param name="Height">Height of the screen part in cells.</param>
/// <param name="PixelWidth">Width of the image in pixels.</param>
/// <param name="PixelHeight">Height of the image in pixels.</param>
/// <param name="Frame">The frame that was drawn.</param>
/// <param name="Region">The clipped region, when one was requested.</param>
/// <param name="Path">The file the image was written to, when <c>--output</c> was given.</param>
internal sealed record ScreenImageResult(
    string Format,
    int Width,
    int Height,
    int PixelWidth,
    int PixelHeight,
    long Frame,
    DiagnosticsRegion? Region,
    string? Path);

/// <summary>
/// Draws the screen of a session as an image.
/// </summary>
internal static class ScreenImage
{
    /// <summary>
    /// Builds the scene of <paramref name="screen"/> (read with cells).
    /// </summary>
    /// <param name="screen">The screen, with <see cref="PtyScreenResult.Cells"/>.</param>
    /// <returns>The scene both writers draw.</returns>
    public static FrameScene BuildScene(PtyScreenResult screen)
    {
        // The cursor is in screen cells; a region moves the origin.
        (int X, int Y)? cursor = screen.Cursor is { Visible: true } at
            ? (at.X - (screen.Region?.X ?? 0), at.Y - (screen.Region?.Y ?? 0))
            : null;
        return FrameSceneBuilder.Build(screen.Cells ?? [], cursor);
    }
}
