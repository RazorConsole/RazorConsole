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
/// Turns characters into <see cref="GlyphBitmap"/>s with the embedded JetBrains Mono (SIL Open Font License; see
/// <c>Fonts/OFL.txt</c>), and keeps them for the next time.
/// </summary>
internal sealed class GlyphRenderer
{
    // The slant of synthetic italics: the top of a glyph moves right by this much of its height.
    private const float Slant = 0.2f;

    // Box drawing and block elements fill the whole cell, so lines meet across rows even where the font's line is
    // a little shorter or taller than the cell.
    private const int BoxStart = 0x2500;
    private const int BoxEnd = 0x259F;

    private static readonly Lazy<TrueTypeFont> Regular = new(() => Load("JetBrainsMono-Regular.ttf"));
    private static readonly Lazy<TrueTypeFont> Bold = new(() => Load("JetBrainsMono-Bold.ttf"));

    private readonly FrameColorScheme _scheme;
    private readonly Dictionary<(int Codepoint, bool Bold, bool Italic), GlyphBitmap?> _cache = [];

    public GlyphRenderer(FrameColorScheme scheme)
    {
        _scheme = scheme;
    }

    /// <summary>
    /// Returns whether the font has a glyph for <paramref name="codepoint"/>.
    /// </summary>
    /// <param name="codepoint">The Unicode code point.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public static bool HasGlyph(int codepoint) => Regular.Value.GetGlyphIndex(codepoint) != 0;

    /// <summary>
    /// Draws a glyph.
    /// </summary>
    /// <param name="codepoint">The Unicode code point.</param>
    /// <param name="bold">Whether to use the bold face.</param>
    /// <param name="italic">Whether to slant the glyph.</param>
    /// <returns>The glyph, or <see langword="null"/> when the font has none or it has no outline, like a space.</returns>
    public GlyphBitmap? Render(int codepoint, bool bold, bool italic)
    {
        var key = (codepoint, bold, italic);
        if (!_cache.TryGetValue(key, out var bitmap))
        {
            bitmap = RenderGlyph(bold ? Bold.Value : Regular.Value, codepoint, italic);
            _cache[key] = bitmap;
        }

        return bitmap;
    }

    private static TrueTypeFont Load(string name)
    {
        using var stream = typeof(GlyphRenderer).Assembly.GetManifestResourceStream("RazorConsole.Cli.Imaging." + name)
            ?? throw new InvalidOperationException($"The font '{name}' is not embedded.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return new TrueTypeFont(memory.ToArray());
    }

    private GlyphBitmap? RenderGlyph(TrueTypeFont font, int codepoint, bool italic)
    {
        var glyph = font.GetGlyphIndex(codepoint);
        if (glyph == 0)
        {
            return null;
        }

        var contours = font.GetOutline(glyph);
        if (contours.Count == 0)
        {
            return null;
        }

        // Font units to pixels, y down from the top of the cell.
        float scaleX;
        float scaleY;
        float baseline;
        var slant = 0f;
        if (codepoint is >= BoxStart and <= BoxEnd)
        {
            scaleX = (float)_scheme.CellWidth / font.AdvanceWidth;
            scaleY = (float)_scheme.CellHeight / (font.Ascender - font.Descender);
            baseline = font.Ascender * scaleY;
        }
        else
        {
            scaleX = scaleY = (float)_scheme.FontSize / font.UnitsPerEm;
            baseline = _scheme.BaselineOffset;
            slant = italic ? Slant : 0;
        }

        var polygons = new List<List<(float X, float Y)>>(contours.Count);
        float minX = float.MaxValue;
        float minY = float.MaxValue;
        float maxX = float.MinValue;
        float maxY = float.MinValue;
        foreach (var contour in contours)
        {
            var polygon = Flatten(contour, scaleX, scaleY, baseline, slant);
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
        var width = (int)MathF.Ceiling(maxX) - originX + 1;
        var height = (int)MathF.Ceiling(maxY) - originY + 1;
        var rasterizer = new CoverageRasterizer(width, height);
        foreach (var polygon in polygons)
        {
            for (var i = 0; i < polygon.Count; i++)
            {
                var from = polygon[i];
                var to = polygon[(i + 1) % polygon.Count];
                rasterizer.AddEdge(from.X - originX, from.Y - originY, to.X - originX, to.Y - originY);
            }
        }

        var bitmap = new GlyphBitmap(originX, originY, width, height, rasterizer.ToCoverage());

        // The font draws these a little past the cell so that neighbours overlap, but blending the overlap twice
        // shows as a bright seam; they are cut to the cell instead and meet exactly.
        return codepoint is >= BoxStart and <= BoxEnd ? Crop(bitmap, _scheme.CellWidth, _scheme.CellHeight) : bitmap;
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
    private static List<(float X, float Y)> Flatten(OutlinePoint[] contour, float scaleX, float scaleY, float baseline, float slant)
    {
        var points = new List<(float X, float Y, bool On)>(contour.Length + 2);
        foreach (var point in contour)
        {
            points.Add(((point.X * scaleX) + (point.Y * scaleY * slant), baseline - (point.Y * scaleY), point.OnCurve));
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
