// Copyright (c) RazorConsole. All rights reserved.

using System.Globalization;
using System.Text;
using RazorConsole.Core.Layout;

namespace RazorConsole.Cli.Dev;

/// <summary>
/// One line of the log on the screen.
/// </summary>
/// <param name="Label">The time and source, on the first line of an entry; otherwise blank and as wide.</param>
/// <param name="Text">The part of the message or detail on this line.</param>
/// <param name="Level">The entry's level.</param>
/// <param name="IsDetail">Whether the text is from the detail.</param>
internal sealed record DevLogLine(string Label, string Text, DevEventLevel Level, bool IsDetail);

/// <summary>
/// Lays the log out in lines of a given width.
/// </summary>
internal static class DevLog
{
    private const int LabelWidth = 18;
    private static readonly string NoLabel = new(' ', LabelWidth);

    public static IReadOnlyList<DevLogLine> Layout(IReadOnlyList<DevEvent> events, int width)
    {
        var textWidth = Math.Max(10, width - LabelWidth);
        var lines = new List<DevLogLine>();
        foreach (var entry in events)
        {
            var label = $"{entry.Time.ToString("HH:mm:ss", CultureInfo.InvariantCulture)}  {entry.Source}".PadRight(LabelWidth);
            foreach (var text in Wrap(entry.Message, textWidth))
            {
                lines.Add(new DevLogLine(label, text, entry.Level, IsDetail: false));
                label = NoLabel;
            }

            foreach (var text in Wrap(entry.Detail ?? string.Empty, textWidth))
            {
                lines.Add(new DevLogLine(NoLabel, text, entry.Level, IsDetail: true));
            }
        }

        return lines;
    }

    /// <summary>
    /// Puts items next to each other, on as many lines as they need.
    /// </summary>
    internal static IReadOnlyList<string> Flow(IEnumerable<string> items, int width)
    {
        const string Gap = "  ";
        var lines = new List<string>();
        foreach (var item in items)
        {
            if (lines.Count > 0 && TextMetrics.CellWidth(lines[^1]) + Gap.Length + TextMetrics.CellWidth(item) <= width)
            {
                lines[^1] += Gap + item;
            }
            else
            {
                lines.Add(item);
            }
        }

        return lines;
    }

    /// <summary>
    /// Breaks text at line breaks and after <paramref name="width"/> cells. Control characters are left out.
    /// </summary>
    internal static IEnumerable<string> Wrap(string text, int width)
    {
        if (text.Length == 0)
        {
            yield break;
        }

        foreach (var source in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = new StringBuilder();
            var used = 0;
            foreach (var rune in source.Replace("\t", "    ", StringComparison.Ordinal).EnumerateRunes())
            {
                if (Rune.IsControl(rune))
                {
                    continue;
                }

                var cells = TextMetrics.CellWidth(rune);
                if (used + cells > width)
                {
                    yield return line.ToString();
                    line.Clear();
                    used = 0;
                }

                line.Append(rune);
                used += cells;
            }

            yield return line.ToString();
        }
    }
}
