// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Core.Diagnostics.Imaging;

namespace RazorConsole.Cli.Imaging;

/// <summary>
/// The coverage of one glyph, positioned relative to the top-left corner of its cell.
/// </summary>
/// <param name="X">The pixel column of the left edge; negative when the glyph reaches into the previous cell.</param>
/// <param name="Y">The pixel row of the top edge.</param>
/// <param name="Width">The width in pixels.</param>
/// <param name="Height">The height in pixels.</param>
/// <param name="Coverage">How much of each pixel the glyph covers, 0 to 255, row by row.</param>
internal sealed record GlyphBitmap(int X, int Y, int Width, int Height, byte[] Coverage);

/// <summary>
/// One layer of a color emoji.
/// </summary>
/// <param name="Bitmap">The coverage, positioned relative to the emoji's first cell.</param>
/// <param name="Color">The fill, or <see langword="null"/> for the color of the text.</param>
internal sealed record EmojiLayer(GlyphBitmap Bitmap, PaletteColor? Color);

/// <summary>
/// Turns characters into <see cref="GlyphBitmap"/>s with the fonts of a <see cref="FontSet"/>, and keeps them for the
/// next time.
/// </summary>
internal sealed class GlyphRenderer
{
    // The slant of synthetic italics: the top of a glyph moves right by this much of its height.
    private const float Slant = 0.2f;

    // Box drawing and block elements fill the whole cell, so lines meet across rows even where the font's line is
    // a little shorter or taller than the cell.
    private const int BoxStart = 0x2500;
    private const int BoxEnd = 0x259F;

    // The Powerline separators: their outline is stretched to the cell, so they meet the background next to them.
    private const int SeparatorStart = 0xE0B0;
    private const int SeparatorEnd = 0xE0D4;

    private const int BrailleStart = 0x2800;
    private const int BrailleEnd = 0x28FF;

    private readonly FrameColorScheme _scheme;
    private readonly FontSet _fonts;
    private readonly Dictionary<(int Codepoint, bool Bold, bool Italic), GlyphBitmap?> _cache = [];

    private readonly Dictionary<(int Codepoint, int Columns), IReadOnlyList<EmojiLayer>?> _emoji = [];

    public GlyphRenderer(FrameColorScheme scheme, FontSet? fonts = null)
    {
        _scheme = scheme;
        _fonts = fonts ?? FontSet.Default;
    }

    /// <summary>
    /// Returns whether <paramref name="codepoint"/> can be drawn.
    /// </summary>
    /// <param name="codepoint">The Unicode code point.</param>
    /// <returns><see langword="true"/> when a font has its glyph, or it is a braille pattern.</returns>
    public bool HasGlyph(int codepoint)
        => codepoint is >= BrailleStart and <= BrailleEnd || _fonts.Find(codepoint, bold: false) is not null
            || _fonts.FindEmoji(codepoint) is not null;

    /// <summary>
    /// Draws a color emoji, as large as fits in <paramref name="columns"/> cells.
    /// </summary>
    /// <param name="codepoint">The Unicode code point.</param>
    /// <param name="columns">How many cells it covers.</param>
    /// <param name="preferred">
    /// Whether to draw the emoji even when a text font has the character, as for one that is two cells wide. Otherwise
    /// a check mark or a star stays the text symbol the app colored.
    /// </param>
    /// <returns>The layers, bottom first, or <see langword="null"/> to draw the character as text.</returns>
    public IReadOnlyList<EmojiLayer>? RenderEmoji(int codepoint, int columns, bool preferred)
    {
        if (!preferred && _fonts.Find(codepoint, bold: false) is not null)
        {
            return null;
        }

        var key = (codepoint, columns);
        if (!_emoji.TryGetValue(key, out var layers))
        {
            layers = DrawEmoji(codepoint, columns);
            _emoji[key] = layers;
        }

        return layers;
    }

    private IReadOnlyList<EmojiLayer>? DrawEmoji(int codepoint, int columns)
    {
        if (_fonts.FindEmoji(codepoint) is not var (font, glyph, colored))
        {
            return null;
        }

        var outlines = colored.Select(layer => (Contours: font.GetOutline(layer.Glyph), layer.Color)).Where(static layer => layer.Contours.Count > 0).ToList();
        if (outlines.Count == 0)
        {
            return null;
        }

        // The advance is the emoji's square; the drawing is centered in the cells.
        var bounds = Bounds([.. outlines.SelectMany(static layer => layer.Contours)]);
        var width = columns * _scheme.CellWidth;
        var scale = Math.Min(width, _scheme.CellHeight) / (float)font.GetAdvanceWidth(glyph);
        var offsetX = (width / 2f) - ((bounds.Left + bounds.Right) / 2 * scale);
        var baseline = (_scheme.CellHeight / 2f) + ((bounds.Top + bounds.Bottom) / 2 * scale);

        var layers = new List<EmojiLayer>(outlines.Count);
        foreach (var (contours, color) in outlines)
        {
            if (Crop(Fill(contours, scale, scale, offsetX, baseline, slant: 0), width, _scheme.CellHeight) is { } bitmap)
            {
                layers.Add(new EmojiLayer(bitmap, color));
            }
        }

        return layers.Count == 0 ? null : layers;
    }

    /// <summary>
    /// Draws a glyph.
    /// </summary>
    /// <param name="codepoint">The Unicode code point.</param>
    /// <param name="bold">Whether to use the bold face.</param>
    /// <param name="italic">Whether to slant the glyph.</param>
    /// <returns>The glyph, or <see langword="null"/> when no font has it or it has no outline, like a space.</returns>
    public GlyphBitmap? Render(int codepoint, bool bold, bool italic)
    {
        var key = (codepoint, bold, italic);
        if (!_cache.TryGetValue(key, out var bitmap))
        {
            bitmap = RenderGlyph(codepoint, bold, italic);
            _cache[key] = bitmap;
        }

        return bitmap;
    }

    private GlyphBitmap? RenderGlyph(int codepoint, bool bold, bool italic)
    {
        if (_fonts.Find(codepoint, bold) is not var (font, glyph, isSymbol))
        {
            // Spinners are braille, which few fonts have; its dots are simple enough to draw.
            return codepoint is >= BrailleStart and <= BrailleEnd ? Braille(codepoint - BrailleStart) : null;
        }

        var contours = font.GetOutline(glyph);
        if (contours.Count == 0)
        {
            return null;
        }

        var box = codepoint is >= BoxStart and <= BoxEnd;
        var separator = codepoint is >= SeparatorStart and <= SeparatorEnd;

        // Font units to pixels, y down from the top of the cell.
        float scaleX;
        float scaleY;
        float baseline;
        var offsetX = 0f;
        var slant = 0f;
        if (box)
        {
            scaleX = (float)_scheme.CellWidth / font.AdvanceWidth;
            scaleY = (float)_scheme.CellHeight / (font.Ascender - font.Descender);
            baseline = font.Ascender * scaleY;
        }
        else if (separator || isSymbol)
        {
            var bounds = Bounds(contours);
            if (bounds.Right <= bounds.Left || bounds.Top <= bounds.Bottom)
            {
                return null;
            }

            if (separator)
            {
                scaleX = _scheme.CellWidth / (bounds.Right - bounds.Left);
                scaleY = _scheme.CellHeight / (bounds.Top - bounds.Bottom);
                offsetX = -bounds.Left * scaleX;
                baseline = bounds.Top * scaleY;
            }
            else
            {
                // An icon keeps its shape, fits in its cell and sits in the middle of the line.
                var width = Math.Max(font.GetAdvanceWidth(glyph), bounds.Right - bounds.Left);
                scaleX = scaleY = Math.Min(_scheme.CellWidth / width, _scheme.CellHeight / (bounds.Top - bounds.Bottom));
                offsetX = (_scheme.CellWidth / 2f) - ((bounds.Left + bounds.Right) / 2 * scaleX);
                baseline = (_scheme.CellHeight / 2f) + ((bounds.Top + bounds.Bottom) / 2 * scaleY);
            }
        }
        else
        {
            scaleX = scaleY = (float)_scheme.FontSize / font.UnitsPerEm;
            baseline = _scheme.BaselineOffset;
            slant = italic ? Slant : 0;
        }

        var bitmap = Fill(contours, scaleX, scaleY, offsetX, baseline, slant);

        // The font draws these a little past the cell so that neighbours overlap, but blending the overlap twice
        // shows as a bright seam; they are cut to the cell instead and meet exactly.
        return box || separator ? Crop(bitmap, _scheme.CellWidth, _scheme.CellHeight) : bitmap;
    }

    private static GlyphBitmap Fill(IReadOnlyList<OutlinePoint[]> contours, float scaleX, float scaleY, float offsetX, float baseline, float slant)
    {
        var polygons = new List<List<(float X, float Y)>>(contours.Count);
        float minX = float.MaxValue;
        float minY = float.MaxValue;
        float maxX = float.MinValue;
        float maxY = float.MinValue;
        foreach (var contour in contours)
        {
            var polygon = Flatten(contour, scaleX, scaleY, offsetX, baseline, slant);
            foreach (var (x, y) in polygon)
            {
                minX = Math.Min(minX, x);
                maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y);
                maxY = Math.Max(maxY, y);
            }

            polygons.Add(polygon);
        }

        var originX = (int)MathF.Floor(minX);
        var originY = (int)MathF.Floor(minY);
        var pixelWidth = (int)MathF.Ceiling(maxX) - originX + 1;
        var pixelHeight = (int)MathF.Ceiling(maxY) - originY + 1;
        var rasterizer = new CoverageRasterizer(pixelWidth, pixelHeight);
        foreach (var polygon in polygons)
        {
            for (var i = 0; i < polygon.Count; i++)
            {
                var from = polygon[i];
                var to = polygon[(i + 1) % polygon.Count];
                rasterizer.AddEdge(from.X - originX, from.Y - originY, to.X - originX, to.Y - originY);
            }
        }

        return new GlyphBitmap(originX, originY, pixelWidth, pixelHeight, rasterizer.ToCoverage());
    }

    // A braille pattern is two columns of four dots; bit n of the code point says whether dot n + 1 is raised.
    private GlyphBitmap? Braille(int dots)
    {
        if (dots == 0)
        {
            return null;
        }

        var width = _scheme.CellWidth;
        var height = _scheme.CellHeight;
        var coverage = new byte[width * height];
        var size = Math.Max(1, Math.Min(width / 4, height / 8));
        ReadOnlySpan<(int Column, int Row)> places = [(0, 0), (0, 1), (0, 2), (1, 0), (1, 1), (1, 2), (0, 3), (1, 3)];
        for (var bit = 0; bit < places.Length; bit++)
        {
            if ((dots & (1 << bit)) == 0)
            {
                continue;
            }

            var (column, row) = places[bit];
            var left = Math.Max(0, (((2 * column) + 1) * width / 4) - (size / 2));
            var top = Math.Max(0, (((2 * row) + 1) * height / 8) - (size / 2));
            for (var y = top; y < Math.Min(height, top + size); y++)
            {
                for (var x = left; x < Math.Min(width, left + size); x++)
                {
                    coverage[(y * width) + x] = 255;
                }
            }
        }

        return new GlyphBitmap(0, 0, width, height, coverage);
    }

    private static (float Left, float Right, float Bottom, float Top) Bounds(IReadOnlyList<OutlinePoint[]> contours)
    {
        var left = float.MaxValue;
        var right = float.MinValue;
        var bottom = float.MaxValue;
        var top = float.MinValue;
        foreach (var contour in contours)
        {
            foreach (var point in contour)
            {
                left = Math.Min(left, point.X);
                right = Math.Max(right, point.X);
                bottom = Math.Min(bottom, point.Y);
                top = Math.Max(top, point.Y);
            }
        }

        return (left, right, bottom, top);
    }

    private static GlyphBitmap? Crop(GlyphBitmap bitmap, int width, int height)
    {
        var left = Math.Max(0, bitmap.X);
        var top = Math.Max(0, bitmap.Y);
        var right = Math.Min(width, bitmap.X + bitmap.Width);
        var bottom = Math.Min(height, bitmap.Y + bitmap.Height);
        if (right <= left || bottom <= top)
        {
            return null;
        }

        var cropped = new byte[(right - left) * (bottom - top)];
        for (var y = top; y < bottom; y++)
        {
            Array.Copy(bitmap.Coverage, ((y - bitmap.Y) * bitmap.Width) + (left - bitmap.X), cropped, (y - top) * (right - left), right - left);
        }

        return new GlyphBitmap(left, top, right - left, bottom - top, cropped);
    }

    // Converts the contour to a polygon in pixels: quadratic curves become short straight edges.
    private static List<(float X, float Y)> Flatten(OutlinePoint[] contour, float scaleX, float scaleY, float offsetX, float baseline, float slant)
    {
        var points = new List<(float X, float Y, bool On)>(contour.Length + 2);
        foreach (var point in contour)
        {
            points.Add(((point.X * scaleX) + (point.Y * scaleY * slant) + offsetX, baseline - (point.Y * scaleY), point.OnCurve));
        }

        // The walk below starts on a point of the curve: rotate to one, or add the middle of two control points.
        var firstOn = points.FindIndex(static point => point.On);
        if (firstOn < 0)
        {
            var last = points[^1];
            points.Insert(0, ((points[0].X + last.X) / 2, (points[0].Y + last.Y) / 2, true));
        }
        else if (firstOn > 0)
        {
            points = [.. points.Skip(firstOn), .. points.Take(firstOn)];
        }

        points.Add(points[0]);

        var polygon = new List<(float X, float Y)> { (points[0].X, points[0].Y) };
        var current = (X: points[0].X, Y: points[0].Y);
        var index = 1;
        while (index < points.Count)
        {
            var point = points[index];
            if (point.On)
            {
                polygon.Add((point.X, point.Y));
                current = (point.X, point.Y);
                index++;
                continue;
            }

            // An off-curve point controls a curve to the next point; between two of them the curve ends halfway.
            var next = points[Math.Min(index + 1, points.Count - 1)];
            var end = next.On ? (next.X, next.Y) : ((point.X + next.X) / 2, (point.Y + next.Y) / 2);
            AddQuadratic(polygon, current, (point.X, point.Y), end);
            current = end;
            index += next.On ? 2 : 1;
        }

        if (polygon.Count > 1 && polygon[^1] == polygon[0])
        {
            polygon.RemoveAt(polygon.Count - 1);
        }

        return polygon;
    }

    private static void AddQuadratic(List<(float X, float Y)> polygon, (float X, float Y) from, (float X, float Y) control, (float X, float Y) to)
    {
        // About one edge per two pixels of the control polygon keeps the error far below a pixel at text sizes.
        var length = MathF.Sqrt(((control.X - from.X) * (control.X - from.X)) + ((control.Y - from.Y) * (control.Y - from.Y)))
            + MathF.Sqrt(((to.X - control.X) * (to.X - control.X)) + ((to.Y - control.Y) * (to.Y - control.Y)));
        var steps = Math.Clamp((int)MathF.Ceiling(length / 2), 2, 16);
        for (var i = 1; i <= steps; i++)
        {
            var t = (float)i / steps;
            var u = 1 - t;
            polygon.Add(((u * u * from.X) + (2 * u * t * control.X) + (t * t * to.X), (u * u * from.Y) + (2 * u * t * control.Y) + (t * t * to.Y)));
        }
    }
}
