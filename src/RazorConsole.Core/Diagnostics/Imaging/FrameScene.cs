// Copyright (c) RazorConsole. All rights reserved.

namespace RazorConsole.Core.Diagnostics.Imaging;

/// <summary>
/// The colors and cell metrics a frame is drawn with. The values are fixed for now; a theme parameter can be added
/// later without changing the scene.
/// </summary>
/// <param name="Foreground">The color of text without a foreground, <c>#rrggbb</c>.</param>
/// <param name="Background">The color of cells without a background, <c>#rrggbb</c>.</param>
/// <param name="CellWidth">The width of one cell in pixels.</param>
/// <param name="CellHeight">The height of one cell in pixels.</param>
/// <param name="FontSize">The font size in pixels.</param>
/// <param name="BaselineOffset">The distance from the top of a cell to the text baseline in pixels.</param>
/// <param name="FontFamily">The CSS font stack.</param>
internal sealed record FrameColorScheme(
    string Foreground,
    string Background,
    int CellWidth,
    int CellHeight,
    int FontSize,
    int BaselineOffset,
    string FontFamily)
{
    /// <summary>
    /// Gets the scheme used by every image: light text on a dark background, 9 by 18 pixel cells.
    /// </summary>
    public static FrameColorScheme Default { get; } = new(
        "#cccccc",
        "#1e1e1e",
        9,
        18,
        15,
        14,
        "'Cascadia Mono', 'DejaVu Sans Mono', Menlo, Consolas, 'Liberation Mono', monospace");

    /// <summary>
    /// Gets the y offset of an underline from the top of a cell.
    /// </summary>
    public int UnderlineOffset => CellHeight - 2;

    /// <summary>
    /// Gets the y offset of a strikethrough from the top of a cell.
    /// </summary>
    public int StrikethroughOffset => CellHeight / 2;
}

/// <summary>
/// One thing to draw, positioned in cells.
/// </summary>
/// <param name="Column">The zero-based column of the left edge.</param>
/// <param name="Row">The zero-based row.</param>
/// <param name="Columns">The width in cells.</param>
internal abstract record SceneOp(int Column, int Row, int Columns);

/// <summary>
/// A cell-high rectangle of <see cref="Color"/>.
/// </summary>
/// <param name="Column">The zero-based column of the left edge.</param>
/// <param name="Row">The zero-based row.</param>
/// <param name="Columns">The width in cells.</param>
/// <param name="Color">The fill color, <c>#rrggbb</c>.</param>
internal sealed record FillRectOp(int Column, int Row, int Columns, string Color) : SceneOp(Column, Row, Columns);

/// <summary>
/// Text that starts at the left edge of its first cell and fills <see cref="SceneOp.Columns"/> cells: a run of
/// narrow characters, or one wide or multi-code-unit grapheme.
/// </summary>
/// <param name="Column">The zero-based column of the left edge.</param>
/// <param name="Row">The zero-based row.</param>
/// <param name="Columns">The width in cells.</param>
/// <param name="Text">The text.</param>
/// <param name="Color">The text color, <c>#rrggbb</c>.</param>
/// <param name="Bold">Whether the text is bold.</param>
/// <param name="Italic">Whether the text is italic.</param>
internal sealed record TextRunOp(int Column, int Row, int Columns, string Text, string Color, bool Bold, bool Italic)
    : SceneOp(Column, Row, Columns);

/// <summary>
/// A one pixel line across cells.
/// </summary>
/// <param name="Column">The zero-based column of the left edge.</param>
/// <param name="Row">The zero-based row.</param>
/// <param name="Columns">The width in cells.</param>
/// <param name="Strikethrough">Whether the line is a strikethrough rather than an underline.</param>
/// <param name="Color">The line color, <c>#rrggbb</c>.</param>
internal sealed record LineOp(int Column, int Row, int Columns, bool Strikethrough, string Color) : SceneOp(Column, Row, Columns);

/// <summary>
/// An invisible, clickable area that opens <see cref="Uri"/>.
/// </summary>
/// <param name="Column">The zero-based column of the left edge.</param>
/// <param name="Row">The zero-based row.</param>
/// <param name="Columns">The width in cells.</param>
/// <param name="Uri">The link target.</param>
internal sealed record LinkAreaOp(int Column, int Row, int Columns, string Uri) : SceneOp(Column, Row, Columns);

/// <summary>
/// The outline of the cursor cell.
/// </summary>
/// <param name="Column">The zero-based column.</param>
/// <param name="Row">The zero-based row.</param>
/// <param name="Color">The outline color, <c>#rrggbb</c>.</param>
internal sealed record CursorOp(int Column, int Row, string Color) : SceneOp(Column, Row, 1);

/// <summary>
/// A frame as a list of draw operations: the layout that the SVG and PNG writers share.
/// </summary>
/// <param name="Columns">The width in cells.</param>
/// <param name="Rows">The height in cells.</param>
/// <param name="Scheme">The colors and metrics.</param>
/// <param name="Ops">The operations in drawing order: fills, text, lines, links, cursor.</param>
internal sealed record FrameScene(int Columns, int Rows, FrameColorScheme Scheme, IReadOnlyList<SceneOp> Ops)
{
    /// <summary>
    /// Gets the image width in pixels.
    /// </summary>
    public int PixelWidth => Columns * Scheme.CellWidth;

    /// <summary>
    /// Gets the image height in pixels.
    /// </summary>
    public int PixelHeight => Rows * Scheme.CellHeight;
}
