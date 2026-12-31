// Copyright (c) RazorConsole. All rights reserved.

using System.Text;
using Spectre.Console;

namespace RazorConsole.Core.Layout;

public sealed class TextWidget : Widget
{
    public TextWidget(
        string vnodeId,
        string? text,
        Style? style = null,
        string? key = null,
        IReadOnlyDictionary<string, string?>? attributes = null,
        int zIndex = 0,
        string? link = null)
        : base(vnodeId, key, attributes, zIndex: zIndex)
    {
        Text = text ?? string.Empty;
        Style = style;
        Link = link;
    }

    public string Text { get; private set; }

    public Style? Style { get; private set; }

    public string? Link { get; private set; }

    private volatile WrappedText? measured;

    private protected override bool TryCopyFrom(Widget next)
    {
        var other = (TextWidget)next;
        Text = other.Text;
        Style = other.Style;
        Link = other.Link;
        measured = null;
        return true;
    }

    protected override LayoutSize MeasureCore(LayoutContext context, BoxConstraints constraints)
    {
        if (Text.Length == 0 || constraints.MaxWidth == 0 || constraints.MaxHeight == 0)
        {
            return constraints.Constrain(LayoutSize.Empty);
        }

        var wrapped = GetWrapped(constraints.MaxWidth);
        measured = wrapped;

        var height = Math.Min(wrapped.Lines.Length, constraints.MaxHeight);
        var width = wrapped.MaxLineWidthOfFirst(height);

        return constraints.Constrain(new LayoutSize(Math.Min(width, constraints.MaxWidth), height));
    }

    protected override void ArrangeCore(LayoutContext context, LayoutRect bounds)
    {
    }

    protected override void PaintCore(PaintContext context)
    {
        if (Bounds.IsEmpty)
        {
            return;
        }

        var lines = GetWrapped(Bounds.Width).Lines;
        var maxLines = Math.Min(Bounds.Height, lines.Length);
        for (var i = 0; i < maxLines; i++)
        {
            context.Canvas.Write(Bounds.X, Bounds.Y + i, lines[i], Bounds.Width, Style, Link);
        }
    }

    internal string[] GetWrappedLines(int maxWidth) => GetWrapped(maxWidth).Lines;

    /// <summary>
    /// Wraps the text to <paramref name="maxWidth"/>, reusing the result of the last measure when the width matches
    /// (paint wraps at the arranged width, which is normally the measured one) and the shared cache otherwise.
    /// </summary>
    internal WrappedText GetWrapped(int maxWidth)
    {
        var last = measured;
        if (last is not null && last.WrapWidth == maxWidth)
        {
            return last;
        }

        var wrapped = TextLayoutCache.GetOrWrap(Text, maxWidth);
        measured = wrapped;
        return wrapped;
    }

    /// <summary>Wraps <paramref name="text"/> to <paramref name="maxWidth"/> cells without consulting any cache.</summary>
    internal static WrappedText Wrap(string text, int maxWidth)
    {
        if (maxWidth <= 0)
        {
            return new WrappedText(maxWidth, [], []);
        }

        var lines = new List<string>();
        var widths = new List<int>();
        foreach (var line in SplitLines(text))
        {
            if (line.Length == 0)
            {
                lines.Add(string.Empty);
                widths.Add(0);
                continue;
            }

            // Printable ASCII is one cell per char, which makes every width check below a length comparison.
            var ascii = TextMetrics.IsPrintableAscii(line);
            var start = 0;
            while (true)
            {
                var remaining = line.AsSpan(start);
                var remainingWidth = ascii ? remaining.Length : Math.Max(0, TextMetrics.CellWidth(remaining));
                if (remainingWidth <= maxWidth)
                {
                    lines.Add(start == 0 ? line : remaining.ToString());
                    widths.Add(remainingWidth);
                    break;
                }

                var breakIndex = FindWrapIndex(remaining, maxWidth);
                var piece = remaining[..breakIndex].TrimEnd();
                lines.Add(piece.ToString());
                widths.Add(ascii ? piece.Length : Math.Max(0, TextMetrics.CellWidth(piece)));

                start += breakIndex;
                while (start < line.Length && char.IsWhiteSpace(line[start]))
                {
                    start++;
                }

                if (start >= line.Length)
                {
                    break;
                }
            }
        }

        return new WrappedText(maxWidth, lines.ToArray(), widths.ToArray());
    }

    private static string[] SplitLines(string text)
        => text.AsSpan().IndexOfAny('\r', '\n') < 0
            ? [text]
            : text.Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n')
                .Split('\n');

    /// <summary>
    /// Returns the index to break <paramref name="text"/> at so that the first part fits in
    /// <paramref name="maxWidth"/> cells.
    /// </summary>
    private static int FindWrapIndex(ReadOnlySpan<char> text, int maxWidth)
    {
        var width = 0;
        var stringIndex = 0;
        var lastWhitespaceIndex = -1;
        foreach (var rune in text.EnumerateRunes())
        {
            var runeWidth = Math.Max(0, TextMetrics.CellWidth(rune));
            var isWhitespace = Rune.IsWhiteSpace(rune);
            if (width + runeWidth > maxWidth)
            {
                if (isWhitespace && stringIndex > 0)
                {
                    return stringIndex;
                }

                return lastWhitespaceIndex > 0 ? lastWhitespaceIndex : Math.Max(1, stringIndex);
            }

            width += runeWidth;
            stringIndex += rune.Utf16SequenceLength;
            if (isWhitespace)
            {
                lastWhitespaceIndex = stringIndex;
            }
        }

        return text.Length;
    }
}
