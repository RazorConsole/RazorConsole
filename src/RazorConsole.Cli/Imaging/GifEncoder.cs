// Copyright (c) RazorConsole. All rights reserved.

namespace RazorConsole.Cli.Imaging;

/// <summary>
/// Writes an animated GIF, one frame at a time, without any native library.
/// </summary>
/// <remarks>
/// Every frame after the first holds only the rectangle that changed, with its unchanged pixels transparent, and its
/// own color table. A table is exact when the changed pixels have at most 256 colors, which is the usual case for a
/// terminal; otherwise the colors are reduced by median cut.
/// </remarks>
internal sealed class GifEncoder
{
    // Viewers play a delay below 2 hundredths of a second as a tenth of a second.
    private const int MinimumDelay = 2;
    private const int MaximumDelay = ushort.MaxValue;
    private const int MaximumColors = 256;
    private const int MaximumCode = 4096;

    private readonly Stream _output;
    private readonly int _width;
    private readonly int _height;
    private readonly byte[] _previous;
    private Pending? _pending;
    private double _elapsed;
    private long _written;

    public GifEncoder(Stream output, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, ushort.MaxValue);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, ushort.MaxValue);
        _output = output;
        _width = width;
        _height = height;
        _previous = new byte[width * height * 3];

        _output.Write("GIF89a"u8);
        WriteShort(width);
        WriteShort(height);
        _output.Write([0, 0, 0]);

        // The NETSCAPE extension: repeat forever.
        _output.Write([0x21, 0xFF, 0x0B]);
        _output.Write("NETSCAPE2.0"u8);
        _output.Write([0x03, 0x01, 0x00, 0x00, 0x00]);
    }

    /// <summary>
    /// Gets how many images the file holds so far.
    /// </summary>
    public int Frames { get; private set; }

    /// <summary>
    /// Adds a picture that stays on screen for <paramref name="duration"/>.
    /// </summary>
    /// <param name="rgb">The whole picture, three bytes for each pixel.</param>
    /// <param name="duration">How long it shows.</param>
    public void AddFrame(ReadOnlySpan<byte> rgb, TimeSpan duration)
    {
        if (rgb.Length != _previous.Length)
        {
            throw new ArgumentException("The frame has a different size than the animation.", nameof(rgb));
        }

        var first = _pending is null;
        var area = first ? new Area(0, 0, _width, _height) : ChangedArea(rgb);
        if (area is { } changed)
        {
            Flush();
            _pending = Encode(rgb, changed, transparentUnchanged: !first);
            rgb.CopyTo(_previous);
        }

        _elapsed += duration.TotalSeconds;
    }

    /// <summary>
    /// Writes the last frame and the end of the file.
    /// </summary>
    public void Finish()
    {
        Flush();
        _output.WriteByte(0x3B);
        _output.Flush();
    }

    // Delays are whole hundredths, so each is rounded against the total and the animation keeps its length.
    private void Flush()
    {
        if (_pending is not { } frame)
        {
            return;
        }

        var delay = (int)Math.Clamp((long)Math.Round(_elapsed * 100) - _written, MinimumDelay, MaximumDelay);
        _written += delay;

        // Graphic control: keep the picture when the next one is drawn, which covers only what changed.
        _output.Write([0x21, 0xF9, 0x04, (byte)(0x04 | (frame.Transparent >= 0 ? 0x01 : 0))]);
        WriteShort(delay);
        _output.Write([(byte)Math.Max(0, frame.Transparent), 0x00]);

        _output.WriteByte(0x2C);
        WriteShort(frame.Area.X);
        WriteShort(frame.Area.Y);
        WriteShort(frame.Area.Width);
        WriteShort(frame.Area.Height);
        _output.WriteByte((byte)(0x80 | (frame.TableBits - 1)));
        _output.Write(frame.Palette);
        _output.Write(frame.Data);
        Frames++;
    }

    private Area? ChangedArea(ReadOnlySpan<byte> rgb)
    {
        var stride = _width * 3;
        int left = _width, right = -1, top = -1, bottom = -1;
        for (var y = 0; y < _height; y++)
        {
            var row = rgb.Slice(y * stride, stride);
            var old = _previous.AsSpan(y * stride, stride);
            var same = row.CommonPrefixLength(old);
            if (same == stride)
            {
                continue;
            }

            top = top < 0 ? y : top;
            bottom = y;
            left = Math.Min(left, same / 3);
            var end = stride - 1;
            while (row[end] == old[end])
            {
                end--;
            }

            right = Math.Max(right, end / 3);
        }

        return top < 0 ? null : new Area(left, top, right - left + 1, bottom - top + 1);
    }

    private Pending Encode(ReadOnlySpan<byte> rgb, Area area, bool transparentUnchanged)
    {
        const int Unchanged = -1;
        var colors = new int[area.Width * area.Height];
        var counts = new Dictionary<int, int>();
        for (var y = 0; y < area.Height; y++)
        {
            for (var x = 0; x < area.Width; x++)
            {
                var at = (((area.Y + y) * _width) + area.X + x) * 3;
                var color = (rgb[at] << 16) | (rgb[at + 1] << 8) | rgb[at + 2];
                if (transparentUnchanged && color == ((_previous[at] << 16) | (_previous[at + 1] << 8) | _previous[at + 2]))
                {
                    colors[(y * area.Width) + x] = Unchanged;
                    continue;
                }

                colors[(y * area.Width) + x] = color;
                counts[color] = counts.GetValueOrDefault(color) + 1;
            }
        }

        var available = transparentUnchanged ? MaximumColors - 1 : MaximumColors;
        var (table, indexes) = Quantize(counts, available);
        var transparent = transparentUnchanged ? table.Count : -1;
        var used = table.Count + (transparentUnchanged ? 1 : 0);

        var bits = 1;
        while ((1 << bits) < used)
        {
            bits++;
        }

        var palette = new byte[(1 << bits) * 3];
        for (var i = 0; i < table.Count; i++)
        {
            palette[i * 3] = (byte)(table[i] >> 16);
            palette[(i * 3) + 1] = (byte)(table[i] >> 8);
            palette[(i * 3) + 2] = (byte)table[i];
        }

        var pixels = new byte[colors.Length];
        for (var i = 0; i < colors.Length; i++)
        {
            pixels[i] = (byte)(colors[i] == Unchanged ? transparent : indexes[colors[i]]);
        }

        return new Pending(area, palette, bits, transparent, Compress(pixels, Math.Max(2, bits)));
    }

    // Returns the color table and the entry of every color in counts.
    private static (List<int> Table, Dictionary<int, int> Indexes) Quantize(Dictionary<int, int> counts, int available)
    {
        var table = new List<int>(Math.Min(counts.Count, available));
        var indexes = new Dictionary<int, int>(counts.Count);
        if (counts.Count <= available)
        {
            foreach (var color in counts.Keys)
            {
                indexes[color] = table.Count;
                table.Add(color);
            }

            return (table, indexes);
        }

        // Median cut: split the box with the widest channel at its middle pixel until there are enough boxes.
        var boxes = new List<KeyValuePair<int, int>[]> { counts.ToArray() };
        while (boxes.Count < available)
        {
            var best = -1;
            var bestShift = 0;
            var bestRange = 0;
            for (var i = 0; i < boxes.Count; i++)
            {
                var (shift, range) = WidestChannel(boxes[i]);
                if (range > bestRange)
                {
                    (best, bestShift, bestRange) = (i, shift, range);
                }
            }

            if (best < 0)
            {
                break;
            }

            var box = boxes[best];
            Array.Sort(box, (a, b) => ((a.Key >> bestShift) & 0xFF).CompareTo((b.Key >> bestShift) & 0xFF));
            var half = box.Sum(static entry => (long)entry.Value) / 2;
            var cut = 0;
            long seen = 0;
            while (cut < box.Length - 1 && seen < half)
            {
                seen += box[cut++].Value;
            }

            cut = Math.Max(1, cut);
            boxes[best] = box[..cut];
            boxes.Add(box[cut..]);
        }

        // Each box becomes its most used color, so the background and the text keep their exact colors.
        foreach (var box in boxes)
        {
            var color = box.MaxBy(static entry => entry.Value).Key;
            foreach (var entry in box)
            {
                indexes[entry.Key] = table.Count;
            }

            table.Add(color);
        }

        return (table, indexes);
    }

    private static (int Shift, int Range) WidestChannel(KeyValuePair<int, int>[] box)
    {
        var widest = (Shift: 0, Range: 0);
        for (var shift = 0; shift <= 16; shift += 8)
        {
            var low = 255;
            var high = 0;
            foreach (var (color, _) in box)
            {
                var value = (color >> shift) & 0xFF;
                low = Math.Min(low, value);
                high = Math.Max(high, value);
            }

            if (high - low > widest.Range)
            {
                widest = (shift, high - low);
            }
        }

        return widest;
    }

    // GIF's variable-width LZW, split into the sub-blocks of the file, with the minimum code size first.
    private static byte[] Compress(byte[] pixels, int minimumCodeSize)
    {
        var clear = 1 << minimumCodeSize;
        var end = clear + 1;
        var codes = new Dictionary<int, int>();
        var output = new MemoryStream();
        var block = new byte[255];
        var blockLength = 0;
        var buffer = 0;
        var buffered = 0;
        var codeSize = minimumCodeSize + 1;
        var next = end + 1;

        output.WriteByte((byte)minimumCodeSize);
        Emit(clear);
        var prefix = (int)pixels[0];
        for (var i = 1; i < pixels.Length; i++)
        {
            var key = (prefix << 8) | pixels[i];
            if (codes.TryGetValue(key, out var code))
            {
                prefix = code;
                continue;
            }

            Emit(prefix);
            if (next < MaximumCode)
            {
                codes[key] = next++;
                if (next > (1 << codeSize) && codeSize < 12)
                {
                    codeSize++;
                }
            }
            else
            {
                Emit(clear);
                codes.Clear();
                codeSize = minimumCodeSize + 1;
                next = end + 1;
            }

            prefix = pixels[i];
        }

        Emit(prefix);

        // The reader adds one more entry for the last code, and may widen before it reads the end code.
        if (next == (1 << codeSize) && codeSize < 12)
        {
            codeSize++;
        }

        Emit(end);
        if (buffered > 0)
        {
            Put((byte)buffer);
        }

        FlushBlock();
        output.WriteByte(0);
        return output.ToArray();

        void Emit(int code)
        {
            buffer |= code << buffered;
            buffered += codeSize;
            while (buffered >= 8)
            {
                Put((byte)buffer);
                buffer >>= 8;
                buffered -= 8;
            }
        }

        void Put(byte value)
        {
            block[blockLength++] = value;
            if (blockLength == block.Length)
            {
                FlushBlock();
            }
        }

        void FlushBlock()
        {
            if (blockLength > 0)
            {
                output.WriteByte((byte)blockLength);
                output.Write(block, 0, blockLength);
                blockLength = 0;
            }
        }
    }

    private void WriteShort(int value)
    {
        _output.WriteByte((byte)value);
        _output.WriteByte((byte)(value >> 8));
    }

    private readonly record struct Area(int X, int Y, int Width, int Height);

    private sealed record Pending(Area Area, byte[] Palette, int TableBits, int Transparent, byte[] Data);
}
