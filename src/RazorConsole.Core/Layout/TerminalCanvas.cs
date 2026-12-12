// Copyright (c) RazorConsole. All rights reserved.

using System.Globalization;
using System.Text;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace RazorConsole.Core.Layout;

public sealed class TerminalCanvas
{
    // One shared string per printable ASCII character, so writing ASCII text allocates nothing.
    private static readonly string[] AsciiElements = Enumerable.Range(' ', '~' - ' ' + 1).Select(c => ((char)c).ToString()).ToArray();

    private readonly TerminalCell[,] _cells;
    private readonly Stack<LayoutRect> _clipStack = new();

    public TerminalCanvas(int width, int height)
    {
        if (width < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Width cannot be negative.");
        }

        if (height < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height), "Height cannot be negative.");
        }

        Width = width;
        Height = height;
        _cells = new TerminalCell[height, width];
        Clear();
    }

    // A canvas over cells someone else filled (a parsed screen, a copy); it takes the array over.
    internal TerminalCanvas(TerminalCell[,] cells)
    {
        _cells = cells ?? throw new ArgumentNullException(nameof(cells));
        Height = cells.GetLength(0);
        Width = cells.GetLength(1);
    }

    internal TerminalCanvas Copy() => new((TerminalCell[,])_cells.Clone());

    public int Width { get; }

    public int Height { get; }

    private LayoutRect ClipBounds => _clipStack.TryPeek(out var clip)
        ? clip
        : new LayoutRect(0, 0, Width, Height);

    public TerminalCell this[int x, int y]
    {
        get
        {
            ThrowIfOutOfRange(x, y);
            return _cells[y, x];
        }
    }

    public void Clear()
        => Fill(new LayoutRect(0, 0, Width, Height), ' ', style: null);

    public void Fill(LayoutRect rect, char ch, Style? style = null)
    {
        var clipped = rect.Intersect(ClipBounds).Intersect(new LayoutRect(0, 0, Width, Height));
        if (clipped.IsEmpty)
        {
            return;
        }

        var cell = new TerminalCell(ch.ToString(), style);
        for (var y = clipped.Y; y < clipped.Bottom; y++)
        {
            for (var x = clipped.X; x < clipped.Right; x++)
            {
                _cells[y, x] = cell;
            }
        }
    }

    /// <summary>Sets the background of <paramref name="rect"/>, and with <paramref name="foreground"/> its text color too.</summary>
    public void ApplyBackground(LayoutRect rect, Color background, Color? foreground = null)
    {
        var clipped = rect.Intersect(ClipBounds).Intersect(new LayoutRect(0, 0, Width, Height));
        var cellBackground = SpectreCellStyle.ToCellColor(background);
        CellColor? cellForeground = foreground is { } color ? SpectreCellStyle.ToCellColor(color) : null;
        for (var y = clipped.Y; y < clipped.Bottom; y++)
        {
            for (var x = clipped.X; x < clipped.Right; x++)
            {
                var cell = _cells[y, x];
                _cells[y, x] = cell with
                {
                    CellStyle = new CellStyle(cellForeground ?? cell.CellStyle.Foreground, cellBackground, cell.CellStyle.Decoration),
                };
            }
        }
    }

    public void Write(int x, int y, string? text, Style? style = null, string? link = null)
        => Write(x, y, text, maxWidth: null, style, link);

    public void WriteSegments(int x, int y, IEnumerable<Segment> segments, int? maxWidth = null)
    {
        if (segments is null)
        {
            throw new ArgumentNullException(nameof(segments));
        }

        var clip = ClipBounds;
        if (y < clip.Y || y >= clip.Bottom || y < 0 || y >= Height || maxWidth == 0)
        {
            return;
        }

        if (maxWidth < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxWidth), "Maximum width cannot be negative.");
        }

        var cursor = x;
        var written = 0;
        foreach (var segment in segments)
        {
            if (segment.IsLineBreak || string.IsNullOrEmpty(segment.Text))
            {
                continue;
            }

            Write(cursor, y, segment.Text, maxWidth.HasValue ? Math.Max(0, maxWidth.Value - written) : null, segment.Style, segment.Link?.Url);
            var cells = Segment.CellCount([segment]);
            cursor += cells;
            written += cells;
        }
    }

    public void Write(int x, int y, string? text, int? maxWidth, Style? style = null, string? link = null)
    {
        var clip = ClipBounds;
        if (string.IsNullOrEmpty(text) || y < clip.Y || y >= clip.Bottom || y < 0 || y >= Height || maxWidth == 0)
        {
            return;
        }

        if (maxWidth < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxWidth), "Maximum width cannot be negative.");
        }

        var cursor = x;
        var written = 0;
        var cellStyle = SpectreCellStyle.ToCellStyle(style);
        if (TextMetrics.IsPrintableAscii(text.AsSpan()))
        {
            WriteAscii(cursor, y, text.AsSpan(0, Math.Min(text.Length, maxWidth ?? text.Length)), cellStyle, link);
            return;
        }

        var elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            var element = elements.GetTextElement();
            var cells = Segment.CellCount([new Segment(element)]);
            if (cells == 0)
            {
                continue;
            }
            if (maxWidth.HasValue && written + cells > maxWidth.Value)
            {
                return;
            }

            if (cursor + cells > Math.Min(Width, clip.Right))
            {
                return;
            }

            if (cursor >= Math.Max(0, clip.X))
            {
                _cells[y, cursor] = new TerminalCell(element, cellStyle, link);
                for (var continuation = 1; continuation < cells; continuation++)
                {
                    _cells[y, cursor + continuation] = new TerminalCell(string.Empty, cellStyle, link);
                }
            }

            cursor += cells;
            written += cells;
        }
    }

    // Every printable ASCII character is one text element that takes one cell, so no segmentation or measuring is needed.
    private void WriteAscii(int x, int y, ReadOnlySpan<char> text, CellStyle style, string? link)
    {
        var clip = ClipBounds;
        var left = Math.Max(0, clip.X);
        var right = Math.Min(Width, clip.Right);
        for (var i = 0; i < text.Length && x + i < right; i++)
        {
            if (x + i >= left)
            {
                _cells[y, x + i] = new TerminalCell(AsciiElements[text[i] - ' '], style, link);
            }
        }
    }

    public IRenderable ToRenderable()
        => new CanvasRenderable(this);

    /// <summary>Returns whether any part of <paramref name="rect"/> is inside the current clip and the canvas.</summary>
    public bool IsVisible(LayoutRect rect)
        => !rect.Intersect(ClipBounds).Intersect(new LayoutRect(0, 0, Width, Height)).IsEmpty;

    public IDisposable PushClip(LayoutRect rect)
    {
        var clipped = rect.Intersect(ClipBounds).Intersect(new LayoutRect(0, 0, Width, Height));
        _clipStack.Push(clipped);
        return new ClipScope(this);
    }

    internal IEnumerable<Segment> RenderSegments(int maxWidth)
    {
        var width = Math.Min(Width, Math.Max(0, maxWidth));
        for (var y = 0; y < Height; y++)
        {
            foreach (var segment in RenderLine(y, width))
            {
                yield return segment;
            }

            if (y < Height - 1)
            {
                yield return Segment.LineBreak;
            }
        }
    }

    private IEnumerable<Segment> RenderLine(int y, int width)
    {
        if (width == 0)
        {
            yield break;
        }

        var builder = new StringBuilder();
        var run = _cells[y, 0];

        for (var x = 0; x < width; x++)
        {
            var cell = _cells[y, x];
            if (cell.CellStyle != run.CellStyle || cell.Link != run.Link)
            {
                yield return CreateSegment(builder.ToString(), run);
                builder.Clear();
                run = cell;
            }

            builder.Append(cell.Text);
        }

        if (builder.Length > 0)
        {
            yield return CreateSegment(builder.ToString(), run);
        }
    }

    private static Segment CreateSegment(string text, TerminalCell run)
        => new(text, SpectreCellStyle.ToSpectreStyle(run.CellStyle) ?? Style.Plain, run.Link is null ? null : new Link(run.Link));

    private void ThrowIfOutOfRange(int x, int y)
    {
        if (x < 0 || x >= Width)
        {
            throw new ArgumentOutOfRangeException(nameof(x));
        }

        if (y < 0 || y >= Height)
        {
            throw new ArgumentOutOfRangeException(nameof(y));
        }
    }

    private void PopClip()
        => _clipStack.Pop();

    private sealed class ClipScope(TerminalCanvas canvas) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            canvas.PopClip();
            _disposed = true;
        }
    }
}
