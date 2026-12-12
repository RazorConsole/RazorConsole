// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Core.Diagnostics.Imaging;

namespace RazorConsole.Cli.Imaging;

/// <summary>
/// Draws a <see cref="FrameScene"/> as a PNG with <see cref="FrameRasterizer"/> and <see cref="PngEncoder"/>.
/// </summary>
/// <remarks>
/// The embedded fonts cover Latin, Cyrillic, Greek, box drawing, braille, Nerd Font icons, many symbols and color emoji.
/// A character they lack, such as CJK, is drawn as an outlined box over its cells; the SVG keeps the real character.
/// </remarks>
internal static class PngFrameWriter
{
    /// <summary>
    /// Draws the scene.
    /// </summary>
    /// <param name="scene">The scene to draw.</param>
    /// <returns>The PNG file.</returns>
    public static byte[] Write(FrameScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        var image = FrameRasterizer.Rasterize(scene, new GlyphRenderer(scene.Scheme));
        return PngEncoder.Encode(image.Width, image.Height, image.Pixels);
    }
}
