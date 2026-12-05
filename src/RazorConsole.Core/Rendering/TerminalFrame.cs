// Copyright (c) RazorConsole. All rights reserved.

using System.Text;
using RazorConsole.Core.Layout;

namespace RazorConsole.Core.Rendering;

/// <summary>
/// One screen of terminal cells: what a terminal backend is asked to show (<see cref="ITerminal.PresentAsync"/>), and
/// what tests read back from a terminal.
/// </summary>
/// <remarks>
/// A frame never changes after it was created, so a backend may keep it, for example to write only the cells that
/// changed in the next frame. The frame loop creates one for every frame it presents, and <c>RazorConsole.Testing</c>
/// for the screens it captures; backend tests can create their own with <see cref="TerminalFrame(TerminalCanvas, long)"/>.
/// </remarks>
public class TerminalFrame
{
    private readonly TerminalCanvas _canvas;

    /// <summary>
    /// Creates a frame showing the cells of <paramref name="canvas"/>, for example to test a backend's
    /// <see cref="ITerminal.PresentAsync"/>. The cells are copied, so later changes to the canvas do not change the frame.
    /// </summary>
    /// <param name="canvas">The cells to show.</param>
    /// <param name="sequence">The frame's <see cref="Sequence"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="canvas"/> is <see langword="null"/>.</exception>
    public TerminalFrame(TerminalCanvas canvas, long sequence = 0)
        : this(sequence, null, (canvas ?? throw new ArgumentNullException(nameof(canvas))).Copy())
    {
    }

    internal TerminalFrame(long sequence, FrameSource? source, TerminalCanvas canvas)
    {
        Sequence = sequence;
        Source = source;
        _canvas = canvas ?? throw new ArgumentNullException(nameof(canvas));
    }

    /// <summary>
    /// The number of this frame. It grows with every frame of the same terminal, and may skip numbers: frame requests
    /// that were merged into a later frame are never presented.
    /// </summary>
    public long Sequence { get; }

    /// <summary>The width of the frame in cells.</summary>
    public int Width => _canvas.Width;

    /// <summary>The height of the frame in cells.</summary>
    public int Height => _canvas.Height;

    /// <summary>The cell at the zero-based column <paramref name="x"/> and row <paramref name="y"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The cell is outside the frame.</exception>
    public TerminalCell this[int x, int y] => _canvas[x, y];

    /// <summary>The plain text of the frame, one line per row separated by <c>\n</c>.</summary>
    public string ScreenText
    {
        get
        {
            var builder = new StringBuilder();
            for (var y = 0; y < Height; y++)
            {
                if (y > 0)
                {
                    builder.Append('\n');
                }

                AppendLine(builder, y);
            }

            return builder.ToString();
        }
    }

    /// <summary>Whether the frame's text contains <paramref name="text"/> (ordinal comparison).</summary>
    public bool ContainsText(string text) => ScreenText.Contains(text, StringComparison.Ordinal);

    /// <summary>Whether this frame has the same size and cells as <paramref name="other"/>.</summary>
    public bool HasSameCells(TerminalFrame other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (Width != other.Width || Height != other.Height)
        {
            return false;
        }

        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                if (_canvas[x, y] != other._canvas[x, y])
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>The plain text of the zero-based <paramref name="row"/>.</summary>
    public string GetLine(int row)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(row);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(row, Height);
        var builder = new StringBuilder();
        AppendLine(builder, row);
        return builder.ToString();
    }

    /// <summary>Formats the frame for failure messages: a header and the lines of the frame.</summary>
    public virtual string ToDiagnosticString()
    {
        var builder = new StringBuilder();
        builder.Append("Frame ").Append(Sequence)
            .Append(" (").Append(Width).Append('x').Append(Height).Append(')');
        AppendHeaderDetails(builder);
        builder.AppendLine();
        for (var y = 0; y < Height; y++)
        {
            builder.Append(GetLine(y).TrimEnd()).AppendLine();
        }

        AppendFooterDetails(builder);
        return builder.ToString().TrimEnd();
    }

    /// <inheritdoc />
    public override string ToString() => ToDiagnosticString();

    /// <summary>
    /// The source this frame was painted from, with the render it belongs to, or <see langword="null"/> for a frame
    /// that was not painted (a captured screen). Repaints of the same source (animations, scrolling) share it.
    /// </summary>
    internal FrameSource? Source { get; }

    /// <summary>The cells.</summary>
    internal TerminalCanvas Canvas => _canvas;

    private protected virtual void AppendHeaderDetails(StringBuilder builder)
    {
    }

    private protected virtual void AppendFooterDetails(StringBuilder builder)
    {
    }

    private void AppendLine(StringBuilder builder, int row)
    {
        for (var x = 0; x < Width; x++)
        {
            builder.Append(_canvas[x, row].Text);
        }
    }
}
