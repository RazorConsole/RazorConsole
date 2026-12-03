// Copyright (c) RazorConsole. All rights reserved.

using System.Globalization;
using System.Text;

namespace RazorConsole.Core.Diagnostics.Imaging;

/// <summary>
/// Writes a <see cref="FrameScene"/> as an SVG document. The text stays text, so a reader can select and search it.
/// </summary>
internal static class SvgFrameWriter
{
    /// <summary>
    /// Writes the scene.
    /// </summary>
    /// <param name="scene">The scene to write.</param>
    /// <returns>The SVG document.</returns>
    public static string Write(FrameScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        var scheme = scene.Scheme;
        var width = scene.PixelWidth;
        var height = scene.PixelHeight;
        var svg = new StringBuilder();
        svg.Append(CultureInfo.InvariantCulture, $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{width}\" height=\"{height}\" viewBox=\"0 0 {width} {height}\"");
        svg.Append(" font-family=\"").Append(Escape(scheme.FontFamily)).Append('"');
        svg.Append(CultureInfo.InvariantCulture, $" font-size=\"{scheme.FontSize}\">\n");
        svg.Append(CultureInfo.InvariantCulture, $"<rect width=\"{width}\" height=\"{height}\" fill=\"{scheme.Background}\"/>\n");

        foreach (var op in scene.Ops)
        {
            var x = op.Column * scheme.CellWidth;
            var y = op.Row * scheme.CellHeight;
            var w = op.Columns * scheme.CellWidth;
            switch (op)
            {
                case FillRectOp fill:
                    svg.Append(CultureInfo.InvariantCulture, $"<rect x=\"{x}\" y=\"{y}\" width=\"{w}\" height=\"{scheme.CellHeight}\" fill=\"{fill.Color}\"/>\n");
                    break;

                case TextRunOp run:
                    var content = Escape(run.Text);
                    if (content.Length == 0)
                    {
                        break;
                    }

                    svg.Append(CultureInfo.InvariantCulture, $"<text x=\"{x}\" y=\"{y + scheme.BaselineOffset}\" textLength=\"{w}\" lengthAdjust=\"spacing\" fill=\"{run.Color}\"");
                    if (run.Bold)
                    {
                        svg.Append(" font-weight=\"bold\"");
                    }

                    if (run.Italic)
                    {
                        svg.Append(" font-style=\"italic\"");
                    }

                    svg.Append('>').Append(content).Append("</text>\n");
                    break;

                case LineOp line:
                    var lineY = y + (line.Strikethrough ? scheme.StrikethroughOffset : scheme.UnderlineOffset);
                    svg.Append(CultureInfo.InvariantCulture, $"<rect x=\"{x}\" y=\"{lineY}\" width=\"{w}\" height=\"1\" fill=\"{line.Color}\"/>\n");
                    break;

                case LinkAreaOp link:
                    svg.Append("<a href=\"").Append(Escape(link.Uri)).Append("\">");
                    svg.Append(CultureInfo.InvariantCulture, $"<rect x=\"{x}\" y=\"{y}\" width=\"{w}\" height=\"{scheme.CellHeight}\" fill=\"transparent\"/></a>\n");
                    break;

                case CursorOp cursor:
                    svg.Append(CultureInfo.InvariantCulture, $"<rect x=\"{x + 0.5:0.#}\" y=\"{y + 0.5:0.#}\" width=\"{w - 1}\" height=\"{scheme.CellHeight - 1}\" fill=\"none\" stroke=\"{cursor.Color}\"/>\n");
                    break;
            }
        }

        svg.Append("</svg>\n");
        return svg.ToString();
    }

    /// <summary>
    /// Escapes the XML special characters and drops what XML 1.0 cannot hold: control characters and lone surrogates.
    /// </summary>
    private static string Escape(string text)
    {
        var escaped = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            switch (c)
            {
                case '&':
                    escaped.Append("&amp;");
                    break;
                case '<':
                    escaped.Append("&lt;");
                    break;
                case '>':
                    escaped.Append("&gt;");
                    break;
                case '"':
                    escaped.Append("&quot;");
                    break;
                case '\'':
                    escaped.Append("&apos;");
                    break;
                case < ' ':
                case '￾':
                case '￿':
                    break;
                default:
                    if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                    {
                        escaped.Append(c).Append(text[++i]);
                    }
                    else if (!char.IsSurrogate(c))
                    {
                        escaped.Append(c);
                    }

                    break;
            }
        }

        return escaped.ToString();
    }
}
