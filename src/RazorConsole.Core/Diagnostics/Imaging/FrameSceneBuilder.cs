// Copyright (c) RazorConsole. All rights reserved.

using System.Globalization;
using System.Text;
using RazorConsole.Core.Diagnostics.Protocol;

namespace RazorConsole.Core.Diagnostics.Imaging;

/// <summary>
/// Turns the rows of <see cref="ScreenCell"/> of one screen into a <see cref="FrameScene"/>.
/// </summary>
internal static class FrameSceneBuilder
{
    private const double DimBlend = 0.5;

    /// <summary>
    /// Builds the scene.
    /// </summary>
    /// <param name="rows">The rows of cells; a wide character is followed by a cell with empty text.</param>
    /// <param name="cursor">The cell of a visible cursor, or <see langword="null"/>.</param>
    /// <param name="scheme">The colors and metrics; <see cref="FrameColorScheme.Default"/> when <see langword="null"/>.</param>
    /// <returns>The scene.</returns>
    public static FrameScene Build(IReadOnlyList<IReadOnlyList<ScreenCell>> rows, (int X, int Y)? cursor = null, FrameColorScheme? scheme = null)
    {
        ArgumentNullException.ThrowIfNull(rows);
        scheme ??= FrameColorScheme.Default;
        var columns = 0;
        foreach (var row in rows)
        {
            columns = Math.Max(columns, row.Count);
        }

        var fills = new List<SceneOp>();
        var texts = new List<SceneOp>();
        var lines = new List<SceneOp>();
        var links = new List<SceneOp>();
        for (var y = 0; y < rows.Count; y++)
        {
            new RowBuilder(y, scheme, fills, texts, lines, links).Build(rows[y]);
        }

        var ops = new List<SceneOp>(fills.Count + texts.Count + lines.Count + links.Count + 1);
        ops.AddRange(fills);
        ops.AddRange(texts);
        ops.AddRange(lines);
        ops.AddRange(links);
        if (cursor is { } at && at.X >= 0 && at.Y >= 0 && at.X < columns && at.Y < rows.Count)
        {
            ops.Add(new CursorOp(at.X, at.Y, scheme.Foreground));
        }

        return new FrameScene(columns, rows.Count, scheme, ops);
    }

    private static bool Has(IReadOnlyList<string>? decoration, string name)
    {
        if (decoration is null)
        {
            return false;
        }

        for (var i = 0; i < decoration.Count; i++)
        {
            if (decoration[i] == name)
            {
                return true;
            }
        }

        return false;
    }

    private static string Blend(string foreground, string background, double amount)
    {
        if (!TryParse(foreground, out var f) || !TryParse(background, out var b))
        {
            return foreground;
        }

        static int Mix(int from, int to, double amount) => (int)Math.Round(from + ((to - from) * amount));

        return string.Create(
            CultureInfo.InvariantCulture,
            $"#{Mix(f.R, b.R, amount):x2}{Mix(f.G, b.G, amount):x2}{Mix(f.B, b.B, amount):x2}");
    }

    private static bool TryParse(string color, out (int R, int G, int B) rgb)
    {
        rgb = default;
        if (color.Length != 7 || color[0] != '#'
            || !int.TryParse(color.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
        {
            return false;
        }

        rgb = ((value >> 16) & 0xFF, (value >> 8) & 0xFF, value & 0xFF);
        return true;
    }

    /// <summary>
    /// Walks one row and keeps one open run for each of: background, narrow text, underline, strikethrough, link.
    /// </summary>
    private sealed class RowBuilder(int y, FrameColorScheme scheme, List<SceneOp> fills, List<SceneOp> texts, List<SceneOp> lines, List<SceneOp> links)
    {
        private readonly StringBuilder _text = new();
        private string? _fill;
        private int _fillStart;
        private int _textStart;
        private string _textColor = string.Empty;
        private bool _textBold;
        private bool _textItalic;
        private string? _underline;
        private int _underlineStart;
        private string? _strike;
        private int _strikeStart;
        private string? _link;
        private int _linkStart;

        public void Build(IReadOnlyList<ScreenCell> row)
        {
            for (var x = 0; x < row.Count; x++)
            {
                var cell = row[x];
                var decoration = cell.Decoration;
                var bold = Has(decoration, "bold");
                var italic = Has(decoration, "italic");
                var fg = cell.Fg ?? scheme.Foreground;
                var bg = cell.Bg ?? scheme.Background;
                if (Has(decoration, "invert"))
                {
                    (fg, bg) = (bg, fg);
                }

                if (Has(decoration, "dim"))
                {
                    fg = Blend(fg, bg, DimBlend);
                }

                // The second cell of a wide character has empty text and the style of the first.
                var wide = cell.Text.Length > 0 && x + 1 < row.Count && row[x + 1].Text.Length == 0;

                Move(ref _fill, ref _fillStart, bg == scheme.Background ? null : bg, x, CloseFill);
                AddText(cell, x, wide ? 2 : 1, wide, fg, bold, italic, Has(decoration, "conceal"));
                Move(ref _underline, ref _underlineStart, Has(decoration, "underline") ? fg : null, x, CloseUnderline);
                Move(ref _strike, ref _strikeStart, Has(decoration, "strikethrough") ? fg : null, x, CloseStrike);
                Move(ref _link, ref _linkStart, cell.Link, x, CloseLink);

                if (wide)
                {
                    // The open runs cover the continuation cell without a check: it has the style of the first.
                    x++;
                }
            }

            var end = row.Count;
            CloseFill(end);
            CloseText(end);
            CloseUnderline(end);
            CloseStrike(end);
            CloseLink(end);
        }

        private static void Move(ref string? current, ref int start, string? wanted, int x, Action<int> close)
        {
            if (wanted == current)
            {
                return;
            }

            close(x);
            current = wanted;
            start = x;
        }

        // Narrow single-code-unit characters join while the style stays and a space ends the run. A wide or
        // multi-code-unit grapheme is a run of its own, so the writers never depend on the font's advance.
        private void AddText(ScreenCell cell, int x, int span, bool wide, string fg, bool bold, bool italic, bool conceal)
        {
            var visible = cell.Text.Length > 0 && cell.Text != " " && !conceal;
            var joinable = visible && !wide && cell.Text.Length == 1 && !char.IsSurrogate(cell.Text[0]);
            if (joinable)
            {
                if (_text.Length > 0 && (_textColor != fg || _textBold != bold || _textItalic != italic))
                {
                    CloseText(x);
                }

                if (_text.Length == 0)
                {
                    _textStart = x;
                    _textColor = fg;
                    _textBold = bold;
                    _textItalic = italic;
                }

                _text.Append(cell.Text);
                return;
            }

            CloseText(x);
            if (visible)
            {
                texts.Add(new TextRunOp(x, y, span, cell.Text, fg, bold, italic));
            }
        }

        private void CloseFill(int end)
        {
            if (_fill is not null)
            {
                fills.Add(new FillRectOp(_fillStart, y, end - _fillStart, _fill));
            }
        }

        private void CloseText(int end)
        {
            if (_text.Length > 0)
            {
                texts.Add(new TextRunOp(_textStart, y, end - _textStart, _text.ToString(), _textColor, _textBold, _textItalic));
                _text.Clear();
            }
        }

        private void CloseUnderline(int end)
        {
            if (_underline is not null)
            {
                lines.Add(new LineOp(_underlineStart, y, end - _underlineStart, Strikethrough: false, _underline));
            }
        }

        private void CloseStrike(int end)
        {
            if (_strike is not null)
            {
                lines.Add(new LineOp(_strikeStart, y, end - _strikeStart, Strikethrough: true, _strike));
            }
        }

        private void CloseLink(int end)
        {
            if (_link is not null)
            {
                links.Add(new LinkAreaOp(_linkStart, y, end - _linkStart, _link));
            }
        }
    }
}
