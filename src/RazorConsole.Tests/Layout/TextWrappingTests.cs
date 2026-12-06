// Copyright (c) RazorConsole. All rights reserved.


using RazorConsole.Core.Layout;
using Spectre.Console.Rendering;

namespace RazorConsole.Tests.Layout;

public sealed class TextWrappingTests
{
    public static TheoryData<string> Corpus => new()
    {
        "hello world",
        "the quick brown fox jumps over the lazy dog",
        "abcdefghijklmnopqrstuvwxyz",
        "   leading and trailing   ",
        "a  b   c    d",
        "line one\nline two is longer\n\nline four",
        "windows\r\nline endings\rand old mac",
        "你好世界，这是一个测试",
        "日本語のテキスト and english mixed 한국어",
        "😀😀😀😀😀",
        "emoji 😀 in 🚀 the middle of a sentence",
        "é combining ééé marks",
        "family 👨‍👩‍👧 zwj sequence",
        "tab\tseparated\tvalues",
        "ａｂｃ fullwidth ｆｏｒｍｓ",
        string.Empty,
        "\n\n",
    };

    [Theory]
    [MemberData(nameof(Corpus))]
    public void Wrap_MatchesTheOriginalAlgorithm_AtEveryWidth(string text)
    {
        for (var width = 1; width <= 40; width++)
        {
            var wrapped = TextWidget.Wrap(text, width);

            wrapped.Lines.ShouldBe(ReferenceWrap(text, width), $"width {width}");
            wrapped.LineWidths.ShouldBe(wrapped.Lines.Select(CellCount).ToArray(), $"width {width}");
        }
    }

    [Theory]
    [MemberData(nameof(Corpus))]
    public void GetWrappedLines_ReturnsTheSameLinesWithAndWithoutTheCache(string text)
    {
        TextLayoutCache.Clear();

        for (var width = 1; width <= 40; width++)
        {
            var uncached = TextWidget.Wrap(text, width).Lines;

            var cold = new TextWidget("a", text).GetWrappedLines(width);
            var warm = new TextWidget("b", text).GetWrappedLines(width);

            cold.ShouldBe(uncached, $"width {width}");
            warm.ShouldBe(uncached, $"width {width}");
        }
    }

    [Fact]
    public void Wrap_BreaksWideCharactersByCells()
    {
        TextWidget.Wrap("你好世界", 4).Lines.ShouldBe(["你好", "世界"]);
        TextWidget.Wrap("你好世界", 5).Lines.ShouldBe(["你好", "世界"]);
        TextWidget.Wrap("你好世界", 3).Lines.ShouldBe(["你", "好", "世", "界"]);
        TextWidget.Wrap("你好世界", 4).LineWidths.ShouldBe([4, 4]);
    }

    [Fact]
    public void Wrap_BreaksEmojiByCellsWithoutSplittingSurrogates()
    {
        var wrapped = TextWidget.Wrap("😀😀😀", 4);

        wrapped.Lines.ShouldBe(["😀😀", "😀"]);
        wrapped.LineWidths.ShouldBe([4, 2]);
    }

    [Fact]
    public void Wrap_PrefersBreakingAtWhitespaceBeforeWideCharacters()
    {
        TextWidget.Wrap("ab 你好世", 5).Lines.ShouldBe(["ab", "你好", "世"]);
    }

    [Fact]
    public void Wrap_SplitsLongUnbrokenWordsAtTheWidth()
    {
        var wrapped = TextWidget.Wrap("abcdefghij", 4);

        wrapped.Lines.ShouldBe(["abcd", "efgh", "ij"]);
        wrapped.LineWidths.ShouldBe([4, 4, 2]);
    }

    [Fact]
    public void Wrap_HandlesAVeryLongUnbrokenWord()
    {
        var text = new string('x', 100_000);

        var wrapped = TextWidget.Wrap(text, 80);

        wrapped.Lines.Length.ShouldBe(1250);
        wrapped.Lines.ShouldAllBe(line => line.Length == 80);
        string.Concat(wrapped.Lines).ShouldBe(text);
    }

    [Fact]
    public void Wrap_KeepsAWideCharacterWhenNarrowerThanItself()
    {
        TextWidget.Wrap("你", 1).Lines.ShouldBe(["你"]);
    }

    [Fact]
    public void Wrap_ReturnsNothingForANonPositiveWidth()
    {
        TextWidget.Wrap("hello", 0).Lines.ShouldBeEmpty();
        TextWidget.Wrap("hello", -3).Lines.ShouldBeEmpty();
    }

    [Fact]
    public void GetWrapped_ReusesTheResultOfMeasureWhenTheWidthMatches()
    {
        var widget = new TextWidget("t", "the quick brown fox jumps over the lazy dog");
        var engine = new LayoutEngine();

        var result = engine.Layout(widget, new BoxConstraints(0, 10, 0, 20));

        var measured = widget.GetWrapped(10);
        widget.GetWrapped(10).ShouldBeSameAs(measured);
        result.Size.Width.ShouldBe(measured.MaxLineWidth);
        result.Size.Height.ShouldBe(measured.Lines.Length);
    }

    [Fact]
    public void GetWrapped_RewrapsWhenThePaintWidthDiffersFromTheMeasuredWidth()
    {
        var widget = new TextWidget("t", "the quick brown fox");
        var wide = widget.GetWrapped(30);

        var narrow = widget.GetWrapped(8);

        narrow.ShouldNotBeSameAs(wide);
        narrow.Lines.ShouldBe(ReferenceWrap("the quick brown fox", 8));
        widget.GetWrapped(30).Lines.ShouldBe(wide.Lines);
    }

    [Fact]
    public void Cache_SharesOneResultBetweenWidgetsWithTheSameTextAndWidth()
    {
        TextLayoutCache.Clear();

        var first = new TextWidget("a", "shared text for two widgets").GetWrapped(7);
        var second = new TextWidget("b", "shared text for two widgets").GetWrapped(7);
        var otherWidth = new TextWidget("c", "shared text for two widgets").GetWrapped(9);

        second.ShouldBeSameAs(first);
        otherWidth.ShouldNotBeSameAs(first);
    }

    [Fact]
    public void Cache_StaysCorrectWhenFarMoreEntriesThanItsBoundAreAdded()
    {
        TextLayoutCache.Clear();

        for (var i = 0; i < 6000; i++)
        {
            var text = $"entry number {i} with some words to wrap";
            new TextWidget("w", text).GetWrappedLines(12).ShouldBe(ReferenceWrap(text, 12));
        }

        var again = "entry number 5999 with some words to wrap";
        new TextWidget("w", again).GetWrappedLines(12).ShouldBe(ReferenceWrap(again, 12));
    }

    [Fact]
    public async Task Cache_IsSafeToUseFromSeveralThreads()
    {
        TextLayoutCache.Clear();
        var texts = Enumerable.Range(0, 3000).Select(i => $"text {i} 你好 😀 wraps over several lines").ToArray();

        var tasks = Enumerable.Range(0, 8).Select(worker => Task.Run(() =>
        {
            for (var i = 0; i < texts.Length; i++)
            {
                var text = texts[(i + worker * 37) % texts.Length];
                var width = 5 + (i % 11);
                new TextWidget("w", text).GetWrappedLines(width).ShouldBe(ReferenceWrap(text, width));
            }
        }));

        await Task.WhenAll(tasks);
    }

    [Fact]
    public void Measure_UsesCellWidthsOfWideText()
    {
        var widget = new TextWidget("t", "你好世界");
        var engine = new LayoutEngine();

        engine.Layout(widget, new BoxConstraints(0, 8, 0, 5)).Size.ShouldBe(new LayoutSize(8, 1));
        engine.Layout(new TextWidget("t", "你好世界"), new BoxConstraints(0, 5, 0, 5)).Size.ShouldBe(new LayoutSize(4, 2));
    }

    // The wrapping algorithm as it was before the cache, kept as the reference the new one must match.
    private static string[] ReferenceWrap(string text, int maxWidth)
    {
        if (maxWidth <= 0)
        {
            return [];
        }

        var wrapped = new List<string>();
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        foreach (var line in lines)
        {
            var remaining = line;
            if (remaining.Length == 0)
            {
                wrapped.Add(string.Empty);
                continue;
            }

            while (CellCount(remaining) > maxWidth)
            {
                var breakIndex = ReferenceFindWrapIndex(remaining, maxWidth);
                wrapped.Add(remaining[..breakIndex].TrimEnd());
                remaining = remaining[breakIndex..].TrimStart();
                if (remaining.Length == 0)
                {
                    break;
                }
            }

            if (remaining.Length > 0)
            {
                wrapped.Add(remaining);
            }
        }

        return wrapped.ToArray();
    }

    private static int ReferenceFindWrapIndex(string text, int maxWidth)
    {
        var width = 0;
        var stringIndex = 0;
        var lastWhitespaceIndex = -1;
        foreach (var rune in text.EnumerateRunes())
        {
            var runeText = rune.ToString();
            var runeWidth = CellCount(runeText);
            if (width + runeWidth > maxWidth)
            {
                if (string.IsNullOrWhiteSpace(runeText) && stringIndex > 0)
                {
                    return stringIndex;
                }

                return lastWhitespaceIndex > 0 ? lastWhitespaceIndex : Math.Max(1, stringIndex);
            }

            width += runeWidth;
            stringIndex += rune.Utf16SequenceLength;
            if (string.IsNullOrWhiteSpace(runeText))
            {
                lastWhitespaceIndex = stringIndex;
            }
        }

        return text.Length;
    }

    private static int CellCount(string text)
        => Math.Max(0, Segment.CellCount([new Segment(text)]));
}
