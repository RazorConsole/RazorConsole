// Copyright (c) RazorConsole. All rights reserved.

using Spectre.Console;

namespace RazorConsole.Core.Layout;

public enum TableWidgetBorderStyle
{
    None,
    Rounded,
    Square,
    Ascii,
}

public sealed class TableWidget : Widget
{
    private readonly TableWidgetCell[] _allCells;
    private readonly int _columnCount;
    private int[] _columnWidths = [];
    private int[] _preferredColumnWidths = [];
    private int[] _headerRowHeights = [];
    private int[] _bodyRowHeights = [];
    private BoxConstraints _constraints;
    private bool _fittedByArrange;
    private bool _placed;

    public TableWidget(
        string vnodeId,
        IReadOnlyList<TableWidgetRow> headerRows,
        IReadOnlyList<TableWidgetRow> bodyRows,
        TableWidgetBorderStyle border = TableWidgetBorderStyle.Rounded,
        bool expand = false,
        bool showHeaders = true,
        int? width = null,
        Style? borderStyle = null,
        string? key = null,
        IReadOnlyDictionary<string, string?>? attributes = null,
        int zIndex = 0,
        bool columnSeparators = true)
        : base(vnodeId, key, attributes, headerRows.Concat(bodyRows).SelectMany(row => row.Cells).Select(cell => cell.Child).ToArray(), zIndex)
    {
        if (width is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Width must be positive when specified.");
        }

        HeaderRows = headerRows ?? throw new ArgumentNullException(nameof(headerRows));
        BodyRows = bodyRows ?? throw new ArgumentNullException(nameof(bodyRows));
        Border = border;
        Expand = expand;
        ShowHeaders = showHeaders;
        Width = width;
        BorderStyle = borderStyle;
        ColumnSeparators = columnSeparators;
        _allCells = HeaderRows.Concat(BodyRows).SelectMany(row => row.Cells).ToArray();
        _columnCount = Math.Max(MaxCellCount(HeaderRows), MaxCellCount(BodyRows));
    }

    public IReadOnlyList<TableWidgetRow> HeaderRows { get; }

    public IReadOnlyList<TableWidgetRow> BodyRows { get; }

    public TableWidgetBorderStyle Border { get; }

    public bool Expand { get; }

    public bool ShowHeaders { get; }

    public int? Width { get; }

    public Style? BorderStyle { get; }

    /// <summary>Whether a bordered table draws lines between its columns; without them the gap stays blank.</summary>
    public bool ColumnSeparators { get; }

    private int ColumnCount => _columnCount;

    private bool HasBorder => Border != TableWidgetBorderStyle.None;

    private bool HasHeaderSeparator => HasBorder && ShowHeaders && HeaderRows.Count > 0;

    protected override LayoutSize MeasureCore(LayoutContext context, BoxConstraints constraints)
    {
        _constraints = constraints;
        _fittedByArrange = false;
        if (ColumnCount == 0 || constraints.MaxWidth == 0 || constraints.MaxHeight == 0)
        {
            return constraints.Constrain(LayoutSize.Empty);
        }

        MeasureCells(context, constraints);
        _preferredColumnWidths = CalculatePreferredColumnWidths();
        var desiredWidth = Width ?? (Expand ? constraints.MaxWidth : CalculateTotalWidth(_preferredColumnWidths));
        desiredWidth = Math.Min(desiredWidth, constraints.MaxWidth);
        _columnWidths = ResolveColumnWidths(_preferredColumnWidths, desiredWidth);
        FitCellsToColumns(context, constraints.MaxHeight);
        _headerRowHeights = CalculateRowHeights(HeaderRows, _columnWidths);
        _bodyRowHeights = CalculateRowHeights(BodyRows, _columnWidths);

        var desiredHeight = CalculateTotalHeight(_headerRowHeights, _bodyRowHeights);
        return constraints.Constrain(new LayoutSize(CalculateTotalWidth(_columnWidths), desiredHeight));
    }

    protected override void ArrangeCore(LayoutContext context, LayoutRect bounds)
    {
        if (ColumnCount == 0 || bounds.IsEmpty)
        {
            if (_placed)
            {
                ResetCells();
            }

            return;
        }

        if (_fittedByArrange)
        {
            // The last arrange measured cells again for its own bounds; start from the measured state, as a new table does.
            MeasureCore(context, _constraints);
        }

        _placed = true;

        if (_columnWidths.Length != ColumnCount)
        {
            MeasureCells(context, new BoxConstraints(0, bounds.Width, 0, bounds.Height));
            _preferredColumnWidths = CalculatePreferredColumnWidths();
        }

        _columnWidths = ResolveColumnWidths(_preferredColumnWidths, bounds.Width);
        _fittedByArrange = FitCellsToColumns(context, bounds.Height);
        _headerRowHeights = CalculateRowHeights(HeaderRows, _columnWidths);
        _bodyRowHeights = CalculateRowHeights(BodyRows, _columnWidths);

        var y = bounds.Y + (HasBorder ? 1 : 0);
        ArrangeRows(context, HeaderRows, _headerRowHeights, bounds, ref y);
        if (HasHeaderSeparator)
        {
            y++;
        }

        ArrangeRows(context, BodyRows, _bodyRowHeights, bounds, ref y);
    }

    protected override void PaintCore(PaintContext context)
    {
        if (Bounds.IsEmpty)
        {
            return;
        }

        if (HasBorder)
        {
            PaintBorder(context.Canvas);
        }

        foreach (var cell in _allCells)
        {
            cell.Child.Paint(context);
        }

        for (var rowIndex = 0; rowIndex < BodyRows.Count; rowIndex++)
        {
            var row = BodyRows[rowIndex];
            if (row.Background is { } background)
            {
                var inset = HasBorder ? 1 : 0;
                context.Canvas.ApplyBackground(
                    new LayoutRect(row.Bounds.X + inset, row.Bounds.Y, Math.Max(0, row.Bounds.Width - 2 * inset), row.Bounds.Height),
                    background);
                if (row.Foreground is { } foreground)
                {
                    // Cells only: the column separators keep the border color.
                    foreach (var cell in row.Cells)
                    {
                        context.Canvas.ApplyBackground(cell.Bounds, background, foreground);
                    }
                }
            }
        }
    }

    public override LayoutBox CreateLayoutBox()
    {
        var boxes = new List<LayoutBox>(HeaderRows.Count + BodyRows.Count);
        AddRowLayoutBoxes(boxes, HeaderRows, "thead");
        AddRowLayoutBoxes(boxes, BodyRows, "tbody");
        return new LayoutBox(VNodeId, Bounds, ZIndex, boxes.ToArray());
    }

    private void MeasureCells(LayoutContext context, BoxConstraints constraints)
    {
        foreach (var cell in _allCells)
        {
            cell.Child.Measure(context, new BoxConstraints(0, constraints.MaxWidth, 0, constraints.MaxHeight));
            cell.PreferredWidth = cell.Child.DesiredSize.Width;
        }
    }

    // Like Spectre's Table, content wider than its resolved column is measured again at the column width,
    // so wrapping content wraps (and grows the row) instead of being cropped.
    // Returns whether any cell was measured again.
    private bool FitCellsToColumns(LayoutContext context, int maxHeight)
        => FitRowsToColumns(context, HeaderRows, maxHeight) | FitRowsToColumns(context, BodyRows, maxHeight);

    private bool FitRowsToColumns(LayoutContext context, IReadOnlyList<TableWidgetRow> rows, int maxHeight)
    {
        var fitted = false;
        for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
        {
            var row = rows[rowIndex];
            for (var column = 0; column < row.Cells.Count && column < _columnWidths.Length; column++)
            {
                var cell = row.Cells[column];
                var contentWidth = Math.Max(0, _columnWidths[column] - cell.PaddingLeft - cell.PaddingRight);
                var targetWidth = Math.Min(contentWidth, cell.PreferredWidth);
                if (cell.Child.DesiredSize.Width != targetWidth)
                {
                    cell.Child.Measure(context, new BoxConstraints(0, targetWidth, 0, maxHeight));
                    fitted = true;
                }
            }
        }

        return fitted;
    }

    private int[] CalculatePreferredColumnWidths()
    {
        var widths = new int[ColumnCount];
        AccumulatePreferredWidths(HeaderRows, widths);
        AccumulatePreferredWidths(BodyRows, widths);

        for (var column = 0; column < widths.Length; column++)
        {
            widths[column] = Math.Max(1, widths[column]);
        }

        return widths;
    }

    private static void AccumulatePreferredWidths(IReadOnlyList<TableWidgetRow> rows, int[] widths)
    {
        for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
        {
            var row = rows[rowIndex];
            for (var column = 0; column < row.Cells.Count; column++)
            {
                var cell = row.Cells[column];
                widths[column] = Math.Max(widths[column], cell.Width ?? cell.Child.DesiredSize.Width + cell.PaddingLeft + cell.PaddingRight);
            }
        }
    }

    private static int MaxCellCount(IReadOnlyList<TableWidgetRow> rows)
    {
        var count = 0;
        for (var i = 0; i < rows.Count; i++)
        {
            count = Math.Max(count, rows[i].Cells.Count);
        }

        return count;
    }

    private static int Sum(int[] values)
    {
        var total = 0;
        foreach (var value in values)
        {
            total += value;
        }

        return total;
    }

    private int[] ResolveColumnWidths(int[] preferredColumns, int targetWidth)
    {
        var available = Math.Max(0, targetWidth - VerticalLineCount);
        if (preferredColumns.Length == 0 || available == 0)
        {
            return new int[preferredColumns.Length];
        }

        var widths = (int[])preferredColumns.Clone();
        var preferred = Sum(widths);
        if (available >= preferred)
        {
            // Like Spectre's TableColumn.Width: a column with a fixed width does not grow.
            var growable = new List<int>(widths.Length);
            for (var column = 0; column < widths.Length; column++)
            {
                if (!IsFixedWidth(column))
                {
                    growable.Add(column);
                }
            }

            if (growable.Count == 0)
            {
                for (var column = 0; column < widths.Length; column++)
                {
                    growable.Add(column);
                }
            }

            var remaining = available - preferred;
            var next = 0;
            while (remaining > 0)
            {
                widths[growable[next % growable.Count]]++;
                next++;
                remaining--;
            }

            return widths;
        }

        var total = preferred;
        while (total > available)
        {
            var widestIndex = 0;
            for (var i = 1; i < widths.Length; i++)
            {
                if (widths[i] > widths[widestIndex])
                {
                    widestIndex = i;
                }
            }

            if (widths[widestIndex] <= 1)
            {
                break;
            }

            widths[widestIndex]--;
            total--;
        }

        return widths;
    }

    private bool IsFixedWidth(int column)
        => HasFixedWidth(HeaderRows, column) || HasFixedWidth(BodyRows, column);

    private static bool HasFixedWidth(IReadOnlyList<TableWidgetRow> rows, int column)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            if (column < rows[i].Cells.Count && rows[i].Cells[column].Width is not null)
            {
                return true;
            }
        }

        return false;
    }

    private int[] CalculateRowHeights(IReadOnlyList<TableWidgetRow> rows, int[] columnWidths)
    {
        var heights = new int[rows.Count];
        for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
        {
            var row = rows[rowIndex];
            var height = 1;
            for (var column = 0; column < row.Cells.Count && column < columnWidths.Length; column++)
            {
                var cell = row.Cells[column];
                height = Math.Max(height, cell.Child.DesiredSize.Height + cell.PaddingTop + cell.PaddingBottom);
            }

            heights[rowIndex] = height;
        }

        return heights;
    }

    internal override void ResetArrange()
    {
        base.ResetArrange();
        ResetCells();
    }

    private void ResetCells()
    {
        _placed = false;
        foreach (var row in HeaderRows.Concat(BodyRows))
        {
            row.Bounds = LayoutRect.Empty;
        }

        foreach (var cell in _allCells)
        {
            cell.Bounds = LayoutRect.Empty;
            cell.Child.ResetArrange();
        }
    }

    private void ArrangeRows(LayoutContext context, IReadOnlyList<TableWidgetRow> rows, int[] rowHeights, LayoutRect tableBounds, ref int y)
    {
        for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
        {
            var row = rows[rowIndex];
            var rowHeight = rowHeights[rowIndex];
            var x = tableBounds.X + (HasBorder ? 1 : 0);
            row.Bounds = new LayoutRect(tableBounds.X, y, tableBounds.Width, rowHeight);

            for (var column = 0; column < row.Cells.Count && column < _columnWidths.Length; column++)
            {
                var columnWidth = _columnWidths[column];
                var cell = row.Cells[column];
                cell.Bounds = new LayoutRect(x, y, columnWidth, rowHeight);
                ArrangeCell(context, cell);
                x += columnWidth + (HasBorder ? 1 : 0);
            }

            y += rowHeight;
        }
    }

    private static void ArrangeCell(LayoutContext context, TableWidgetCell cell)
    {
        var contentWidth = Math.Max(0, cell.Bounds.Width - cell.PaddingLeft - cell.PaddingRight);
        var contentHeight = Math.Max(0, cell.Bounds.Height - cell.PaddingTop - cell.PaddingBottom);
        var childWidth = Math.Min(contentWidth, cell.Child.DesiredSize.Width);
        var childHeight = Math.Min(contentHeight, cell.Child.DesiredSize.Height);
        var horizontalOffset = cell.Alignment switch
        {
            HorizontalAlignment.Center => Math.Max(0, (contentWidth - childWidth) / 2),
            HorizontalAlignment.Right => Math.Max(0, contentWidth - childWidth),
            _ => 0,
        };
        var childX = cell.Bounds.X + cell.PaddingLeft + horizontalOffset;
        var childY = cell.Bounds.Y + cell.PaddingTop;
        cell.Child.Arrange(context, new LayoutRect(childX, childY, childWidth, childHeight));
    }

    private void PaintBorder(TerminalCanvas canvas)
    {
        var chars = ResolveBorderChars(Border);
        var right = Bounds.Right - 1;
        var bottom = Bounds.Bottom - 1;

        if (Bounds.Width == 1 || Bounds.Height == 1)
        {
            canvas.Fill(Bounds, chars.Horizontal, BorderStyle);
            return;
        }

        var vertical = chars.Vertical.ToString();
        for (var y = Bounds.Y + 1; y < bottom; y++)
        {
            canvas.Write(Bounds.X, y, vertical, BorderStyle);
            canvas.Write(right, y, vertical, BorderStyle);

            if (!ColumnSeparators)
            {
                continue;
            }

            var x = Bounds.X;
            for (var column = 0; column < _columnWidths.Length - 1; column++)
            {
                x += _columnWidths[column] + 1;
                canvas.Write(x, y, vertical, BorderStyle);
            }
        }

        PaintHorizontalBorder(canvas, Bounds.Y, chars.TopLeft, chars.TopJoin, chars.TopRight, chars.Horizontal);
        if (HasHeaderSeparator)
        {
            var separatorY = Bounds.Y + 1 + Sum(_headerRowHeights);
            if (separatorY < bottom)
            {
                PaintHorizontalBorder(canvas, separatorY, chars.LeftJoin, chars.CenterJoin, chars.RightJoin, chars.Horizontal);
            }
        }

        PaintHorizontalBorder(canvas, bottom, chars.BottomLeft, chars.BottomJoin, chars.BottomRight, chars.Horizontal);
    }

    private void PaintHorizontalBorder(TerminalCanvas canvas, int y, char left, char join, char right, char horizontal)
    {
        // Without separators the line runs on through the gap, in the line's own character.
        var columnJoin = ColumnSeparators ? join : horizontal;
        var joinText = columnJoin.ToString();
        var rightText = right.ToString();
        canvas.Write(Bounds.X, y, left.ToString(), BorderStyle);
        var x = Bounds.X + 1;
        for (var column = 0; column < _columnWidths.Length; column++)
        {
            canvas.Fill(new LayoutRect(x, y, _columnWidths[column], 1), horizontal, BorderStyle);
            x += _columnWidths[column];
            canvas.Write(x, y, column == _columnWidths.Length - 1 ? rightText : joinText, BorderStyle);
            x++;
        }
    }

    private void AddRowLayoutBoxes(List<LayoutBox> boxes, IReadOnlyList<TableWidgetRow> rows, string sectionName)
    {
        for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
        {
            var row = rows[rowIndex];
            var cellBoxes = new LayoutBox[row.Cells.Count];
            for (var i = 0; i < cellBoxes.Length; i++)
            {
                var cell = row.Cells[i];
                cellBoxes[i] = new LayoutBox(cell.VNodeId, cell.Bounds, ZIndex, [cell.Child.CreateLayoutBox()]);
            }

            boxes.Add(new LayoutBox($"{VNodeId}:{sectionName}:{rowIndex}", row.Bounds, ZIndex, cellBoxes));
        }
    }

    private int CalculateTotalWidth(int[] columnWidths)
        => Sum(columnWidths) + VerticalLineCount;

    private int CalculateTotalHeight(int[] headerRowHeights, int[] bodyRowHeights)
        => Sum(headerRowHeights)
            + Sum(bodyRowHeights)
            + (HasBorder ? 2 : 0)
            + (HasHeaderSeparator ? 1 : 0);

    private int VerticalLineCount => HasBorder ? ColumnCount + 1 : 0;

    private static TableBorderChars ResolveBorderChars(TableWidgetBorderStyle border)
        => border switch
        {
            TableWidgetBorderStyle.Ascii => new TableBorderChars('-', '|', '+', '+', '+', '+', '+', '+', '+', '+', '+'),
            TableWidgetBorderStyle.Square => new TableBorderChars('─', '│', '┌', '┬', '┐', '├', '┼', '┤', '└', '┴', '┘'),
            _ => new TableBorderChars('─', '│', '╭', '┬', '╮', '├', '┼', '┤', '╰', '┴', '╯'),
        };

    private readonly record struct TableBorderChars(
        char Horizontal,
        char Vertical,
        char TopLeft,
        char TopJoin,
        char TopRight,
        char LeftJoin,
        char CenterJoin,
        char RightJoin,
        char BottomLeft,
        char BottomJoin,
        char BottomRight);
}

public sealed class TableWidgetRow
{
    public TableWidgetRow(IReadOnlyList<TableWidgetCell> cells, Color? background = null, Color? foreground = null)
    {
        Cells = cells ?? throw new ArgumentNullException(nameof(cells));
        Background = background;
        Foreground = foreground;
    }

    public IReadOnlyList<TableWidgetCell> Cells { get; }

    public Color? Background { get; }

    /// <summary>Text color over <see cref="Background"/>, replacing the cells' own; only with a background.</summary>
    public Color? Foreground { get; }

    public LayoutRect Bounds { get; internal set; }
}

public sealed class TableWidgetCell
{
    public TableWidgetCell(
        string vnodeId,
        Widget child,
        HorizontalAlignment alignment = HorizontalAlignment.Left,
        int paddingLeft = 1,
        int paddingTop = 0,
        int paddingRight = 1,
        int paddingBottom = 0,
        int? width = null)
    {
        if (paddingLeft < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(paddingLeft), "Padding cannot be negative.");
        }

        if (paddingTop < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(paddingTop), "Padding cannot be negative.");
        }

        if (paddingRight < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(paddingRight), "Padding cannot be negative.");
        }

        if (paddingBottom < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(paddingBottom), "Padding cannot be negative.");
        }

        if (width is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Width must be positive when specified.");
        }

        VNodeId = vnodeId ?? throw new ArgumentNullException(nameof(vnodeId));
        Child = child ?? throw new ArgumentNullException(nameof(child));
        Alignment = alignment;
        PaddingLeft = paddingLeft;
        PaddingTop = paddingTop;
        PaddingRight = paddingRight;
        PaddingBottom = paddingBottom;
        Width = width;
    }

    public string VNodeId { get; }

    public Widget Child { get; }

    public HorizontalAlignment Alignment { get; }

    public int PaddingLeft { get; }

    public int PaddingTop { get; }

    public int PaddingRight { get; }

    public int PaddingBottom { get; }

    public int? Width { get; }

    public LayoutRect Bounds { get; internal set; }

    /// <summary>The child's width when measured without a column limit.</summary>
    internal int PreferredWidth { get; set; }
}
