// Copyright (c) RazorConsole. All rights reserved.

using System.Globalization;
using System.Text;
using RazorConsole.Core.Diagnostics.Imaging;

namespace RazorConsole.Cli.Imaging;

/// <summary>
/// Pixels in <c>R G B</c> order, row by row.
/// </summary>
/// <param name="Width">The width in pixels.</param>
/// <param name="Height">The height in pixels.</param>
/// <param name="Pixels">Three bytes for each pixel.</param>
internal sealed record RgbImage(int Width, int Height, byte[] Pixels);

/// <summary>
/// Draws a <see cref="FrameScene"/> without any native library: it fills rectangles itself and rasterizes glyphs with
/// <see cref="GlyphRenderer"/>. It draws the same operations as <see cref="SvgFrameWriter"/>, so the images have the
/// same layout. PNG screenshots, GIFs and videos are all drawn here.
/// </summary>
internal static class FrameRasterizer
{
    /// <summary>
    /// Draws the scene.
    /// </summary>
    /// <param name="scene">The scene to draw.</param>
    /// <param name="glyphs">The glyphs of the scene's scheme; pass the same one to draw many scenes.</param>
    /// <returns>The image.</returns>
    public static RgbImage Rasterize(FrameScene scene, GlyphRenderer glyphs)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(glyphs);
        var canvas = new Canvas(Math.Max(1, scene.PixelWidth), Math.Max(1, scene.PixelHeight), ParseColor(scene.Scheme.Background));
        var scheme = scene.Scheme;

        // A link area has no pixels, so it is not drawn.
        foreach (var op in scene.Ops)
        {
            var x = op.Column * scheme.CellWidth;
            var y = op.Row * scheme.CellHeight;
            var width = op.Columns * scheme.CellWidth;
            switch (op)
            {
                case FillRectOp fill:
                    canvas.Fill(x, y, width, scheme.CellHeight, ParseColor(fill.Color));
                    break;

                case TextRunOp run:
                    DrawRun(canvas, glyphs, scheme, run, x, y);
                    break;

                case LineOp line:
                    canvas.Fill(x, y + (line.Strikethrough ? scheme.StrikethroughOffset : scheme.UnderlineOffset), width, 1, ParseColor(line.Color));
                    break;

                case CursorOp cursor:
                    canvas.Outline(x, y, width, scheme.CellHeight, ParseColor(cursor.Color), 255);
                    break;
            }
        }

        return new RgbImage(canvas.Width, canvas.Height, canvas.Pixels);
    }

    private static void DrawRun(Canvas canvas, GlyphRenderer glyphs, FrameColorScheme scheme, TextRunOp run, int x, int y)
    {
        var color = ParseColor(run.Color);

        // A run of narrow characters has one cell for each; anything else is one grapheme over its cells.
        if (run.Columns == run.Text.Length && !run.Text.Any(static c => char.IsSurrogate(c) || c == '\uFE0F'))
        {
            for (var i = 0; i < run.Text.Length; i++)
            {
                DrawCharacter(canvas, glyphs, scheme, run.Text[i], run, color, x + (i * scheme.CellWidth), y, scheme.CellWidth);
            }

            return;
        }

        var runes = run.Text.EnumerateRunes().ToList();
        if (runes.Count == 0)
        {
            return;
        }

        var width = run.Columns * scheme.CellWidth;

        // A sequence of emoji (a family, a flag) needs ligatures, so its first one stands for it. U+FE0F asks for the
        // emoji form of a character that also has a text one.
        var preferred = run.Columns > 1 || runes.Any(static rune => rune.Value == 0xFE0F);
        if (glyphs.RenderEmoji(runes[0].Value, run.Columns, preferred) is { } emoji)
        {
            foreach (var layer in emoji)
            {
                var fill = layer.Color;
                canvas.Blend(layer.Bitmap, x, y, fill is { } own ? new Color(own.R, own.G, own.B) : color, fill?.A ?? 255);
            }

            return;
        }

        if (!IsInvisible(runes[0]) && !glyphs.HasGlyph(runes[0].Value))
        {
            canvas.Outline(x + 1, y + 2, width - 2, scheme.CellHeight - 4, color, 128);
            return;
        }

        // Marks that follow the first character (accents, joiners) are drawn over it.
        foreach (var rune in runes)
        {
            if (!IsInvisible(rune) && glyphs.Render(rune.Value, run.Bold, run.Italic) is { } bitmap)
            {
                canvas.Blend(bitmap, x, y, color);
            }
        }
    }

    private static void DrawCharacter(Canvas canvas, GlyphRenderer glyphs, FrameColorScheme scheme, int codepoint, TextRunOp run, Color color, int x, int y, int cellWidth)
    {
        if (IsInvisible(new Rune(codepoint)))
        {
            return;
        }

        if (glyphs.RenderEmoji(codepoint, 1, preferred: false) is { } emoji)
        {
            foreach (var layer in emoji)
            {
                var fill = layer.Color;
                canvas.Blend(layer.Bitmap, x, y, fill is { } own ? new Color(own.R, own.G, own.B) : color, fill?.A ?? 255);
            }
        }
        else if (glyphs.Render(codepoint, run.Bold, run.Italic) is { } bitmap)
        {
            canvas.Blend(bitmap, x, y, color);
        }
        else if (!glyphs.HasGlyph(codepoint))
        {
            canvas.Outline(x + 1, y + 2, cellWidth - 2, scheme.CellHeight - 4, color, 128);
        }
    }

    private static bool IsInvisible(Rune rune)
        => Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark
            || rune.Value is >= 0xFE00 and <= 0xFE0F;

    private static Color ParseColor(string color)
        => new(
            byte.Parse(color.AsSpan(1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture),
            byte.Parse(color.AsSpan(3, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture),
            byte.Parse(color.AsSpan(5, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));

    private readonly record struct Color(byte R, byte G, byte B);

    /// <summary>
    /// An RGB bitmap with the few operations the writer needs.
    /// </summary>
    private sealed class Canvas
    {
        public Canvas(int width, int height, Color background)
        {
            Width = width;
            Height = height;
            Pixels = new byte[width * height * 3];
            Fill(0, 0, width, height, background);
        }

        public int Width { get; }

        public int Height { get; }

        public byte[] Pixels { get; }

        public void Fill(int x, int y, int width, int height, Color color)
        {
            for (var row = Math.Max(0, y); row < Math.Min(Height, y + height); row++)
            {
                for (var column = Math.Max(0, x); column < Math.Min(Width, x + width); column++)
                {
                    Set(column, row, color);
                }
            }
        }

        public void Outline(int x, int y, int width, int height, Color color, int alpha)
        {
            for (var column = x; column < x + width; column++)
            {
                Mix(column, y, color, alpha);
                Mix(column, y + height - 1, color, alpha);
            }

            for (var row = y + 1; row < y + height - 1; row++)
            {
                Mix(x, row, color, alpha);
                Mix(x + width - 1, row, color, alpha);
            }
        }

        public void Blend(GlyphBitmap glyph, int x, int y, Color color, int alpha = 255)
        {
            for (var row = 0; row < glyph.Height; row++)
            {
                for (var column = 0; column < glyph.Width; column++)
                {
                    var coverage = glyph.Coverage[(row * glyph.Width) + column];
                    if (coverage != 0)
                    {
                        Mix(x + glyph.X + column, y + glyph.Y + row, color, ((coverage * alpha) + 127) / 255);
                    }
                }
            }
        }

        private void Set(int x, int y, Color color)
        {
            var at = ((y * Width) + x) * 3;
            Pixels[at] = color.R;
            Pixels[at + 1] = color.G;
            Pixels[at + 2] = color.B;
        }

        private void Mix(int x, int y, Color color, int alpha)
        {
            if (x < 0 || y < 0 || x >= Width || y >= Height)
            {
                return;
            }

            var at = ((y * Width) + x) * 3;
            Pixels[at] = (byte)(Pixels[at] + ((((color.R - Pixels[at]) * alpha) + 127) / 255));
            Pixels[at + 1] = (byte)(Pixels[at + 1] + ((((color.G - Pixels[at + 1]) * alpha) + 127) / 255));
            Pixels[at + 2] = (byte)(Pixels[at + 2] + ((((color.B - Pixels[at + 2]) * alpha) + 127) / 255));
        }
    }
}
