// Copyright (c) RazorConsole. All rights reserved.

using System.Collections.Concurrent;
using System.Text;
using Spectre.Console.Rendering;

namespace RazorConsole.Core.Layout;

/// <summary>
/// The immutable result of wrapping a text to a width. It is published once and then only read, so it can be
/// shared between the layout thread and the thread that paints the frame. Callers must not modify the arrays.
/// </summary>
internal sealed class WrappedText
{
    public WrappedText(int wrapWidth, string[] lines, int[] lineWidths)
    {
        WrapWidth = wrapWidth;
        Lines = lines;
        LineWidths = lineWidths;

        var max = 0;
        foreach (var width in lineWidths)
        {
            max = Math.Max(max, width);
        }

        MaxLineWidth = max;
    }

    /// <summary>Gets the width the text was wrapped to.</summary>
    public int WrapWidth { get; }

    public string[] Lines { get; }

    /// <summary>Gets the cell width of each line, parallel to <see cref="Lines"/>.</summary>
    public int[] LineWidths { get; }

    /// <summary>Gets the widest line in cells.</summary>
    public int MaxLineWidth { get; }

    /// <summary>Gets the widest of the first <paramref name="count"/> lines in cells.</summary>
    public int MaxLineWidthOfFirst(int count)
    {
        if (count >= LineWidths.Length)
        {
            return MaxLineWidth;
        }

        var max = 0;
        for (var i = 0; i < count; i++)
        {
            max = Math.Max(max, LineWidths[i]);
        }

        return max;
    }
}

/// <summary>
/// Cell widths of text. ASCII printable text is one cell per char, everything else goes through Spectre's width
/// tables, so wide (CJK, emoji) and combining characters keep the widths the canvas uses to place them.
/// </summary>
internal static class TextMetrics
{
    public static int CellWidth(string text)
        => IsPrintableAscii(text) ? text.Length : Segment.CellCount([new Segment(text)]);

    public static int CellWidth(ReadOnlySpan<char> text)
        => IsPrintableAscii(text) ? text.Length : Segment.CellCount([new Segment(text.ToString())]);

    public static int CellWidth(Rune rune)
        => IsPrintableAscii(rune) ? 1 : Segment.CellCount([new Segment(rune.ToString())]);

    private static bool IsPrintableAscii(Rune rune) => rune.Value is >= 0x20 and <= 0x7E;

    public static bool IsPrintableAscii(ReadOnlySpan<char> text)
    {
        foreach (var c in text)
        {
            if (c is < (char)0x20 or > (char)0x7E)
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// A bounded, thread-safe cache of wrapped text keyed by the text and the width it is wrapped to. Widgets are rebuilt
/// for every render batch, so a cache outside the widget is what lets unchanged text skip wrapping. The cell width of
/// a string does not depend on style, link or anything else, so the text and the wrap width are the whole key.
/// </summary>
internal static class TextLayoutCache
{
    private const int MaxEntries = 2048;
    private const int MaxCachedTextLength = 4096;

    private static readonly object RotateLock = new();

    // Two generations: entries touched since the last rotation stay in `current`, the rest are dropped on the next one.
    private static ConcurrentDictionary<(string Text, int Width), WrappedText> current = new();
    private static ConcurrentDictionary<(string Text, int Width), WrappedText> previous = new();

    public static WrappedText GetOrWrap(string text, int maxWidth)
    {
        if (text.Length > MaxCachedTextLength)
        {
            return TextWidget.Wrap(text, maxWidth);
        }

        var key = (text, maxWidth);
        var currentGeneration = Volatile.Read(ref current);
        if (currentGeneration.TryGetValue(key, out var wrapped))
        {
            return wrapped;
        }

        if (Volatile.Read(ref previous).TryGetValue(key, out wrapped))
        {
            Add(currentGeneration, key, wrapped);
            return wrapped;
        }

        wrapped = TextWidget.Wrap(text, maxWidth);
        Add(currentGeneration, key, wrapped);
        return wrapped;
    }

    internal static void Clear()
    {
        lock (RotateLock)
        {
            current = new();
            previous = new();
        }
    }

    private static void Add(ConcurrentDictionary<(string Text, int Width), WrappedText> generation, (string, int) key, WrappedText value)
    {
        generation[key] = value;
        if (generation.Count <= MaxEntries)
        {
            return;
        }

        lock (RotateLock)
        {
            if (ReferenceEquals(current, generation))
            {
                previous = generation;
                current = new();
            }
        }
    }
}
