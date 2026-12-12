// Copyright (c) RazorConsole. All rights reserved.

using System.Buffers.Binary;

namespace RazorConsole.Cli.Imaging;

/// <summary>
/// One point of a glyph outline in font units, y up.
/// </summary>
/// <param name="X">The x coordinate.</param>
/// <param name="Y">The y coordinate.</param>
/// <param name="OnCurve">Whether the point is on the curve; an off-curve point is a quadratic control point.</param>
internal readonly record struct OutlinePoint(float X, float Y, bool OnCurve);

/// <summary>
/// A color of a font's palette.
/// </summary>
internal readonly record struct PaletteColor(byte R, byte G, byte B, byte A);

/// <summary>
/// One layer of a color glyph.
/// </summary>
/// <param name="Glyph">The glyph whose outline is filled.</param>
/// <param name="Color">The fill, or <see langword="null"/> for the color of the text.</param>
internal readonly record struct ColorLayer(int Glyph, PaletteColor? Color);

/// <summary>
/// A read-only TrueType font with <c>glyf</c> outlines: just what drawing monospace text needs. It reads the character
/// map (formats 4 and 12), simple and composite glyphs, the advance width and the color layers of version 0 of
/// <c>COLR</c> and <c>CPAL</c>. Hinting, variations and layout (<c>GPOS</c>, <c>GSUB</c>) are not used.
/// </summary>
internal sealed class TrueTypeFont
{
    private const int MaxCompositeDepth = 8;

    private readonly byte[] _data;
    private readonly int _glyf;
    private readonly int _loca;
    private readonly int _cmap;
    private readonly int _cmapFormat;
    private readonly int _hmtx;
    private readonly int _metricCount;
    private readonly int _colr;
    private readonly int _cpal;
    private readonly bool _longLoca;
    private readonly int _glyphCount;

    public TrueTypeFont(byte[] data)
    {
        _data = data;
        var tables = ReadTables();
        var head = Table(tables, "head");
        UnitsPerEm = U16(head + 18);
        _longLoca = I16(head + 50) != 0;
        var hhea = Table(tables, "hhea");
        Ascender = I16(hhea + 4);
        Descender = I16(hhea + 6);
        _hmtx = Table(tables, "hmtx");
        _metricCount = U16(hhea + 34);
        _glyphCount = U16(Table(tables, "maxp") + 4);
        _glyf = Table(tables, "glyf");
        _loca = Table(tables, "loca");
        _colr = tables.GetValueOrDefault("COLR");
        _cpal = tables.GetValueOrDefault("CPAL");
        (_cmap, _cmapFormat) = FindCharacterMap(Table(tables, "cmap"));

        // The font is monospace, so every text glyph is as wide as M, and that is the cell width.
        var reference = GetGlyphIndex('M');
        AdvanceWidth = GetAdvanceWidth(reference == 0 ? 1 : reference);
    }

    /// <summary>
    /// Gets the font units in one em.
    /// </summary>
    public int UnitsPerEm { get; }

    /// <summary>
    /// Gets the distance from the baseline to the top of a line, in font units.
    /// </summary>
    public int Ascender { get; }

    /// <summary>
    /// Gets the distance from the baseline to the bottom of a line, in font units; negative below the baseline.
    /// </summary>
    public int Descender { get; }

    /// <summary>
    /// Gets the advance width of a glyph, in font units.
    /// </summary>
    public int AdvanceWidth { get; }

    /// <summary>
    /// Finds the glyph of a code point.
    /// </summary>
    /// <param name="codepoint">The Unicode code point.</param>
    /// <returns>The glyph index, or 0 when the font has no glyph for it.</returns>
    public int GetGlyphIndex(int codepoint)
        => _cmapFormat == 12 ? LookupFormat12(codepoint) : codepoint <= 0xFFFF ? LookupFormat4(codepoint) : 0;

    /// <summary>
    /// Gets the advance width of one glyph, in font units.
    /// </summary>
    /// <param name="glyph">The glyph index.</param>
    /// <returns>The advance width.</returns>
    public int GetAdvanceWidth(int glyph) => U16(_hmtx + (Math.Clamp(glyph, 0, Math.Max(0, _metricCount - 1)) * 4));

    /// <summary>
    /// Reads the colored layers that make up a glyph, bottom first.
    /// </summary>
    /// <param name="glyph">The glyph index.</param>
    /// <returns>The layers, or <see langword="null"/> when the glyph is not a color glyph.</returns>
    public IReadOnlyList<ColorLayer>? GetColorLayers(int glyph)
    {
        if (_colr == 0 || _cpal == 0)
        {
            return null;
        }

        var bases = _colr + (int)U32(_colr + 4);
        var records = _colr + (int)U32(_colr + 8);
        var low = 0;
        var high = U16(_colr + 2) - 1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            var record = bases + (middle * 6);
            var found = U16(record);
            if (glyph < found)
            {
                high = middle - 1;
            }
            else if (glyph > found)
            {
                low = middle + 1;
            }
            else
            {
                var first = U16(record + 2);
                var layers = new ColorLayer[U16(record + 4)];
                for (var i = 0; i < layers.Length; i++)
                {
                    var layer = records + ((first + i) * 4);
                    layers[i] = new ColorLayer(U16(layer), PaletteColor(U16(layer + 2)));
                }

                return layers;
            }
        }

        return null;
    }

    // An entry of the first palette, or null for 0xFFFF: the color of the text.
    private PaletteColor? PaletteColor(int entry)
    {
        if (entry == 0xFFFF)
        {
            return null;
        }

        var color = _cpal + (int)U32(_cpal + 8) + ((U16(_cpal + 12) + entry) * 4);
        return new PaletteColor(_data[color + 2], _data[color + 1], _data[color], _data[color + 3]);
    }

    /// <summary>
    /// Reads the outline of a glyph as closed contours, with composite glyphs resolved.
    /// </summary>
    /// <param name="glyph">The glyph index.</param>
    /// <returns>The contours; empty for a glyph without an outline, such as the space.</returns>
    public IReadOnlyList<OutlinePoint[]> GetOutline(int glyph)
    {
        var contours = new List<OutlinePoint[]>();
        AddGlyph(glyph, 1, 0, 0, 1, 0, 0, contours, 0);
        return contours;
    }

    private static int Table(Dictionary<string, int> tables, string tag)
        => tables.TryGetValue(tag, out var offset) ? offset : throw new InvalidDataException($"The font has no '{tag}' table.");

    private Dictionary<string, int> ReadTables()
    {
        var count = U16(4);
        var tables = new Dictionary<string, int>(count);
        for (var i = 0; i < count; i++)
        {
            var record = 12 + (i * 16);
            tables[System.Text.Encoding.ASCII.GetString(_data, record, 4)] = (int)U32(record + 8);
        }

        return tables;
    }

    private (int Offset, int Format) FindCharacterMap(int cmap)
    {
        var count = U16(cmap + 2);
        (int Offset, int Format, int Rank) best = (0, 0, -1);
        for (var i = 0; i < count; i++)
        {
            var platform = U16(cmap + 4 + (i * 8));
            var encoding = U16(cmap + 6 + (i * 8));
            var offset = cmap + (int)U32(cmap + 8 + (i * 8));
            var format = U16(offset);
            var rank = (platform, encoding, format) switch
            {
                (3, 10, 12) => 4,
                (0, _, 12) => 3,
                (3, 1, 4) => 2,
                (0, _, 4) => 1,
                _ => -1,
            };
            if (rank > best.Rank)
            {
                best = (offset, format, rank);
            }
        }

        return best.Rank < 0 ? throw new InvalidDataException("The font has no Unicode character map.") : (best.Offset, best.Format);
    }

    private int LookupFormat4(int codepoint)
    {
        var segments = U16(_cmap + 6) / 2;
        var ends = _cmap + 14;
        var starts = ends + (segments * 2) + 2;
        var deltas = starts + (segments * 2);
        var ranges = deltas + (segments * 2);
        for (var i = 0; i < segments; i++)
        {
            if (codepoint > U16(ends + (i * 2)))
            {
                continue;
            }

            var start = U16(starts + (i * 2));
            if (codepoint < start)
            {
                return 0;
            }

            var delta = I16(deltas + (i * 2));
            var rangeOffset = U16(ranges + (i * 2));
            if (rangeOffset == 0)
            {
                return (codepoint + delta) & 0xFFFF;
            }

            var glyph = U16(ranges + (i * 2) + rangeOffset + ((codepoint - start) * 2));
            return glyph == 0 ? 0 : (glyph + delta) & 0xFFFF;
        }

        return 0;
    }

    private int LookupFormat12(int codepoint)
    {
        var groups = (int)U32(_cmap + 12);
        var low = 0;
        var high = groups - 1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            var group = _cmap + 16 + (middle * 12);
            if (codepoint < U32(group))
            {
                high = middle - 1;
            }
            else if (codepoint > U32(group + 4))
            {
                low = middle + 1;
            }
            else
            {
                return (int)(U32(group + 8) + (uint)(codepoint - (int)U32(group)));
            }
        }

        return 0;
    }

    private int GlyphOffset(int glyph, out int length)
    {
        length = 0;
        if (glyph < 0 || glyph >= _glyphCount)
        {
            return -1;
        }

        var from = _longLoca ? (int)U32(_loca + (glyph * 4)) : U16(_loca + (glyph * 2)) * 2;
        var to = _longLoca ? (int)U32(_loca + ((glyph + 1) * 4)) : U16(_loca + ((glyph + 1) * 2)) * 2;
        length = to - from;
        return length <= 0 ? -1 : _glyf + from;
    }

    // The transform maps a glyph's points: x' = a*x + c*y + e, y' = b*x + d*y + f.
    private void AddGlyph(int glyph, float a, float b, float c, float d, float e, float f, List<OutlinePoint[]> contours, int depth)
    {
        var offset = GlyphOffset(glyph, out _);
        if (offset < 0 || depth > MaxCompositeDepth)
        {
            return;
        }

        var contourCount = I16(offset);
        if (contourCount >= 0)
        {
            AddSimpleGlyph(offset, contourCount, a, b, c, d, e, f, contours);
        }
        else
        {
            AddCompositeGlyph(offset + 10, a, b, c, d, e, f, contours, depth);
        }
    }

    private void AddSimpleGlyph(int offset, int contourCount, float a, float b, float c, float d, float e, float f, List<OutlinePoint[]> contours)
    {
        if (contourCount == 0)
        {
            return;
        }

        var position = offset + 10;
        var ends = new int[contourCount];
        for (var i = 0; i < contourCount; i++)
        {
            ends[i] = U16(position + (i * 2));
        }

        var pointCount = ends[^1] + 1;
        position += contourCount * 2;
        position += 2 + U16(position);

        var flags = new byte[pointCount];
        for (var i = 0; i < pointCount; i++)
        {
            var flag = _data[position++];
            flags[i] = flag;
            if ((flag & 0x08) != 0)
            {
                var repeat = _data[position++];
                while (repeat-- > 0 && i + 1 < pointCount)
                {
                    flags[++i] = flag;
                }
            }
        }

        var xs = ReadCoordinates(ref position, flags, 0x02, 0x10);
        var ys = ReadCoordinates(ref position, flags, 0x04, 0x20);
        var start = 0;
        foreach (var end in ends)
        {
            var points = new OutlinePoint[end - start + 1];
            for (var i = start; i <= end; i++)
            {
                var x = xs[i];
                var y = ys[i];
                points[i - start] = new OutlinePoint((a * x) + (c * y) + e, (b * x) + (d * y) + f, (flags[i] & 0x01) != 0);
            }

            contours.Add(points);
            start = end + 1;
        }
    }

    private int[] ReadCoordinates(ref int position, byte[] flags, int shortFlag, int sameFlag)
    {
        var values = new int[flags.Length];
        var value = 0;
        for (var i = 0; i < flags.Length; i++)
        {
            if ((flags[i] & shortFlag) != 0)
            {
                var delta = _data[position++];
                value += (flags[i] & sameFlag) != 0 ? delta : -delta;
            }
            else if ((flags[i] & sameFlag) == 0)
            {
                value += I16(position);
                position += 2;
            }

            values[i] = value;
        }

        return values;
    }

    private void AddCompositeGlyph(int position, float a, float b, float c, float d, float e, float f, List<OutlinePoint[]> contours, int depth)
    {
        const int Words = 0x0001;
        const int XyValues = 0x0002;
        const int Scale = 0x0008;
        const int More = 0x0020;
        const int XyScale = 0x0040;
        const int TwoByTwo = 0x0080;

        int flags;
        do
        {
            flags = U16(position);
            var component = U16(position + 2);
            position += 4;
            float dx = 0;
            float dy = 0;
            if ((flags & Words) != 0)
            {
                dx = I16(position);
                dy = I16(position + 2);
                position += 4;
            }
            else
            {
                dx = (sbyte)_data[position];
                dy = (sbyte)_data[position + 1];
                position += 2;
            }

            // Matching points instead of offsets is not supported: the component stays where it is.
            if ((flags & XyValues) == 0)
            {
                dx = 0;
                dy = 0;
            }

            float ca = 1;
            float cb = 0;
            float cc = 0;
            float cd = 1;
            if ((flags & Scale) != 0)
            {
                ca = cd = F2Dot14(position);
                position += 2;
            }
            else if ((flags & XyScale) != 0)
            {
                ca = F2Dot14(position);
                cd = F2Dot14(position + 2);
                position += 4;
            }
            else if ((flags & TwoByTwo) != 0)
            {
                ca = F2Dot14(position);
                cb = F2Dot14(position + 2);
                cc = F2Dot14(position + 4);
                cd = F2Dot14(position + 6);
                position += 8;
            }

            // The component's own transform comes first, then the parent's.
            var na = (a * ca) + (c * cb);
            var nb = (b * ca) + (d * cb);
            var nc = (a * cc) + (c * cd);
            var nd = (b * cc) + (d * cd);
            var ne = (a * dx) + (c * dy) + e;
            var nf = (b * dx) + (d * dy) + f;
            AddGlyph(component, na, nb, nc, nd, ne, nf, contours, depth + 1);
        }
        while ((flags & More) != 0);
    }

    private float F2Dot14(int offset) => I16(offset) / 16384f;

    private int U16(int offset) => BinaryPrimitives.ReadUInt16BigEndian(_data.AsSpan(offset, 2));

    private int I16(int offset) => BinaryPrimitives.ReadInt16BigEndian(_data.AsSpan(offset, 2));

    private uint U32(int offset) => BinaryPrimitives.ReadUInt32BigEndian(_data.AsSpan(offset, 4));
}
