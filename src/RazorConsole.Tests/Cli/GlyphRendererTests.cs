// Copyright (c) RazorConsole. All rights reserved.

using System.Buffers.Binary;
using System.IO.Compression;
using RazorConsole.Cli.Imaging;
using RazorConsole.Core.Diagnostics.Imaging;
using RazorConsole.Core.Diagnostics.Protocol;

namespace RazorConsole.Tests.Cli;

/// <summary>
/// The pieces behind PNG screenshots: the coverage rasterizer, the embedded font, the PNG encoder and the writer.
/// </summary>
public sealed class GlyphRendererTests
{
    private static readonly FrameColorScheme Scheme = FrameColorScheme.Default;

    [Fact]
    public void Rasterizer_CoversWholePixelsFully_AndPartialPixelsByTheirArea()
    {
        // A square from (1,1) to (3,3) covers four whole pixels; one from (0.5,0.5) to (1.5,1.5) covers a quarter of four.
        var whole = new CoverageRasterizer(4, 4);
        Square(whole, 1, 1, 3, 3);
        var coverage = whole.ToCoverage();
        coverage[(1 * 4) + 1].ShouldBe((byte)255);
        coverage[(2 * 4) + 2].ShouldBe((byte)255);
        coverage[0].ShouldBe((byte)0);
        coverage[(3 * 4) + 3].ShouldBe((byte)0);

        var partial = new CoverageRasterizer(4, 4);
        Square(partial, 0.5f, 0.5f, 1.5f, 1.5f);
        var quarter = partial.ToCoverage();
        foreach (var (x, y) in new[] { (0, 0), (1, 0), (0, 1), (1, 1) })
        {
            quarter[(y * 4) + x].ShouldBeInRange((byte)63, (byte)65);
        }
    }

    [Fact]
    public void Rasterizer_ClampsOverlappingContours_ToFullCoverage_AndIgnoresWhatIsOutside()
    {
        var rasterizer = new CoverageRasterizer(3, 3);
        Square(rasterizer, 0, 0, 2, 2);
        Square(rasterizer, 1, 1, 3, 3);
        Square(rasterizer, -5, -5, -4, -4);

        var coverage = rasterizer.ToCoverage();

        coverage[(1 * 3) + 1].ShouldBe((byte)255);
        coverage[(2 * 3) + 2].ShouldBe((byte)255);
    }

    [Fact]
    public void Font_HasLatinCyrillicAndBoxDrawing_ButNotCjk()
    {
        var glyphs = new GlyphRenderer(Scheme);
        glyphs.HasGlyph('A').ShouldBeTrue();
        glyphs.HasGlyph('Ж').ShouldBeTrue();
        glyphs.HasGlyph('│').ShouldBeTrue();
        glyphs.HasGlyph('日').ShouldBeFalse();
    }

    [Fact]
    public void Glyph_IsDrawnInsideItsCell_AndASpaceHasNoOutline()
    {
        var glyphs = new GlyphRenderer(Scheme);

        glyphs.Render(' ', false, false).ShouldBeNull();
        glyphs.Render('日', false, false).ShouldBeNull();

        var letter = glyphs.Render('H', false, false).ShouldNotBeNull();
        letter.Coverage.Max().ShouldBeGreaterThan((byte)200);
        letter.X.ShouldBeGreaterThanOrEqualTo(0);
        (letter.X + letter.Width).ShouldBeLessThanOrEqualTo(Scheme.CellWidth + 1);
        glyphs.Render('H', true, false).ShouldNotBeNull().Coverage.Sum(static c => c).ShouldBeGreaterThan(letter.Coverage.Sum(static c => c));
    }

    [Fact]
    public void BoxDrawingLine_FillsTheCellFromTopToBottom_SoRowsJoin()
    {
        var line = new GlyphRenderer(Scheme).Render('│', false, false).ShouldNotBeNull();

        line.Y.ShouldBe(0);
        line.Height.ShouldBe(Scheme.CellHeight);
        for (var y = 0; y < line.Height; y++)
        {
            line.Coverage.Skip(y * line.Width).Take(line.Width).Max().ShouldBe((byte)255, $"row {y}");
        }
    }

    [Fact]
    public void IconsAndSymbols_ComeFromTheFallbackFonts_AndFitTheirCell()
    {
        var glyphs = new GlyphRenderer(Scheme);

        // A Font Awesome house, a Material Design icon past the BMP, and a heavy check mark.
        foreach (var codepoint in new[] { 0xF015, 0xF0219, 0x2714 })
        {
            glyphs.HasGlyph(codepoint).ShouldBeTrue($"U+{codepoint:X}");
            var icon = glyphs.Render(codepoint, false, false).ShouldNotBeNull();
            icon.X.ShouldBeGreaterThanOrEqualTo(-1);
            (icon.X + icon.Width).ShouldBeLessThanOrEqualTo(Scheme.CellWidth + 1);
            icon.Y.ShouldBeGreaterThanOrEqualTo(0);
            (icon.Y + icon.Height).ShouldBeLessThanOrEqualTo(Scheme.CellHeight + 1);
        }
    }

    [Fact]
    public void PowerlineSeparator_FillsItsCell_SoItMeetsTheBackgroundBesideIt()
    {
        var arrow = new GlyphRenderer(Scheme).Render(0xE0B0, false, false).ShouldNotBeNull();

        (arrow.X, arrow.Y, arrow.Width, arrow.Height).ShouldBe((0, 0, Scheme.CellWidth, Scheme.CellHeight));
        for (var y = 0; y < arrow.Height; y++)
        {
            arrow.Coverage[y * arrow.Width].ShouldBeGreaterThan((byte)0, $"row {y}");
        }
    }

    [Fact]
    public void Emoji_IsDrawnInItsColors_AndATextSymbolStaysText()
    {
        var glyphs = new GlyphRenderer(Scheme);

        var rocket = glyphs.RenderEmoji(0x1F680, 2, preferred: true).ShouldNotBeNull();

        rocket.Select(static layer => layer.Color).Distinct().Count().ShouldBeGreaterThan(2);
        rocket.ShouldAllBe(layer => layer.Bitmap.X >= 0 && layer.Bitmap.X + layer.Bitmap.Width <= 2 * Scheme.CellWidth);
        rocket.ShouldAllBe(layer => layer.Bitmap.Y >= 0 && layer.Bitmap.Y + layer.Bitmap.Height <= Scheme.CellHeight);

        // The heavy check mark is an emoji too, but in one cell it keeps the color the app gave it.
        glyphs.RenderEmoji(0x2714, 1, preferred: false).ShouldBeNull();
        glyphs.RenderEmoji('A', 1, preferred: true).ShouldBeNull();
    }

    [Fact]
    public void Braille_IsDrawnFromItsDots()
    {
        var glyphs = new GlyphRenderer(Scheme);

        var one = glyphs.Render(0x2801, false, false).ShouldNotBeNull();
        var all = glyphs.Render(0x28FF, false, false).ShouldNotBeNull();

        all.Coverage.Sum(static c => c).ShouldBe(8 * one.Coverage.Sum(static c => c));
        glyphs.Render(0x2800, false, false).ShouldBeNull();
    }

    [Fact]
    public void Scheme_OfTheEmbeddedFontAtItsDefaultSize_IsTheDefaultScheme()
        => FontSet.Default.Scheme(Scheme.FontSize).ShouldBe(Scheme);

    [Fact]
    public void Png_RoundTrips_ThroughItsOwnFilterAndDeflate()
    {
        byte[] rgb = [1, 2, 3, 4, 5, 6, 250, 251, 252, 0, 0, 0, 9, 8, 7, 100, 100, 100];

        var png = PngEncoder.Encode(3, 2, rgb);

        var decoded = DecodePng(png);
        decoded.Width.ShouldBe(3);
        decoded.Height.ShouldBe(2);
        decoded.Pixels.ShouldBe(rgb);
    }

    [Fact]
    public void Frame_IsDrawnWithItsColors_AtTheCellsOfItsOps()
    {
        var cells = new List<IReadOnlyList<ScreenCell>>
        {
            new List<ScreenCell> { new("W", "#ff0000", "#0000ff"), new(" "), new("日", "#00ff00"), new(string.Empty, "#00ff00") },
        };
        var scene = FrameSceneBuilder.Build(cells, (3, 0));

        var image = DecodePng(PngFrameWriter.Write(scene));

        image.Width.ShouldBe(4 * Scheme.CellWidth);
        image.Height.ShouldBe(Scheme.CellHeight);

        // The background of the first cell is blue, and the default background fills the second.
        image.Pixel(0, 0).ShouldBe((0, 0, 255));
        image.Pixel(Scheme.CellWidth + 4, 8).ShouldBe((0x1e, 0x1e, 0x1e));

        // The W has red pixels; the missing CJK glyph is an outline in green, not nothing.
        Enumerable.Range(0, Scheme.CellWidth).SelectMany(x => Enumerable.Range(0, Scheme.CellHeight).Select(y => image.Pixel(x, y)))
            .ShouldContain(pixel => pixel.R > 200 && pixel.B < 100);
        Enumerable.Range(2 * Scheme.CellWidth, 2 * Scheme.CellWidth).SelectMany(x => Enumerable.Range(0, Scheme.CellHeight).Select(y => image.Pixel(x, y)))
            .ShouldContain(pixel => pixel.G > pixel.R + 20);
    }

    private static void Square(CoverageRasterizer rasterizer, float left, float top, float right, float bottom)
    {
        rasterizer.AddEdge(left, top, right, top);
        rasterizer.AddEdge(right, top, right, bottom);
        rasterizer.AddEdge(right, bottom, left, bottom);
        rasterizer.AddEdge(left, bottom, left, top);
    }

    private static DecodedPng DecodePng(byte[] png)
    {
        png.AsSpan(0, 8).ToArray().ShouldBe([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var width = 0;
        var height = 0;
        using var data = new MemoryStream();
        var position = 8;
        while (position < png.Length)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(position));
            var type = System.Text.Encoding.ASCII.GetString(png, position + 4, 4);
            var body = png.AsSpan(position + 8, length);
            if (type == "IHDR")
            {
                width = BinaryPrimitives.ReadInt32BigEndian(body);
                height = BinaryPrimitives.ReadInt32BigEndian(body[4..]);
                body[8].ShouldBe((byte)8);
                body[9].ShouldBe((byte)2);
            }
            else if (type == "IDAT")
            {
                data.Write(body);
            }

            position += 12 + length;
        }

        data.Position = 0;
        using var inflated = new MemoryStream();
        using (var zlib = new ZLibStream(data, CompressionMode.Decompress))
        {
            zlib.CopyTo(inflated);
        }

        var raw = inflated.ToArray();
        var stride = width * 3;
        raw.Length.ShouldBe((stride + 1) * height);
        var pixels = new byte[stride * height];
        for (var y = 0; y < height; y++)
        {
            raw[y * (stride + 1)].ShouldBe((byte)1, "Sub filter");
            for (var i = 0; i < stride; i++)
            {
                var left = i >= 3 ? pixels[(y * stride) + i - 3] : (byte)0;
                pixels[(y * stride) + i] = (byte)(raw[(y * (stride + 1)) + 1 + i] + left);
            }
        }

        return new DecodedPng(width, height, pixels);
    }

    private sealed record DecodedPng(int Width, int Height, byte[] Pixels)
    {
        public (int R, int G, int B) Pixel(int x, int y)
        {
            var at = ((y * Width) + x) * 3;
            return (Pixels[at], Pixels[at + 1], Pixels[at + 2]);
        }
    }
}
