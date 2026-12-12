// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Core.Diagnostics.Imaging;
using RazorConsole.Core.Diagnostics.Protocol;

namespace RazorConsole.Cli.Imaging;

/// <summary>
/// The fonts an image is drawn with, tried in order: the fonts the user gave, then the embedded JetBrains Mono (SIL
/// Open Font License; <c>Fonts/OFL.txt</c>), DejaVu Sans Mono for symbols it lacks (<c>Fonts/DejaVu-LICENSE.txt</c>)
/// and Symbols Nerd Font Mono for icons (<c>Fonts/NerdFontsSymbols-LICENSE.txt</c>). Color emoji come from Twemoji
/// Mozilla (<c>Fonts/Twemoji-LICENSE.txt</c>).
/// </summary>
internal sealed class FontSet
{
    // Line height as a multiple of the font size: what the default scheme uses (18 pixels for 15).
    private const float LineHeight = 1.2f;

    private static readonly Lazy<TrueTypeFont> EmbeddedRegular = new(() => LoadResource("JetBrainsMono-Regular.ttf"));
    private static readonly Lazy<TrueTypeFont> EmbeddedBold = new(() => LoadResource("JetBrainsMono-Bold.ttf"));
    private static readonly Lazy<TrueTypeFont> Fallback = new(() => LoadResource("DejaVuSansMono.ttf"));
    private static readonly Lazy<TrueTypeFont> Symbols = new(() => LoadResource("SymbolsNerdFontMono-Regular.ttf"));

    private static readonly Lazy<TrueTypeFont> Emoji = new(() => LoadResource("TwemojiMozilla.ttf"));

    private readonly TrueTypeFont? _regular;
    private readonly TrueTypeFont? _bold;

    private FontSet(TrueTypeFont? regular, TrueTypeFont? bold)
    {
        _regular = regular;
        _bold = bold;
    }

    /// <summary>
    /// Gets the embedded fonts alone.
    /// </summary>
    public static FontSet Default { get; } = new(null, null);

    /// <summary>
    /// Gets the font that decides the size of a cell.
    /// </summary>
    public TrueTypeFont Primary => _regular ?? EmbeddedRegular.Value;

    /// <summary>
    /// Puts the user's fonts before the embedded ones.
    /// </summary>
    /// <param name="regularPath">A TrueType file for normal text, or <see langword="null"/> for the embedded one.</param>
    /// <param name="boldPath">A TrueType file for bold text, or <see langword="null"/> to use the regular one.</param>
    /// <returns>The fonts.</returns>
    /// <exception cref="DiagnosticsProtocolException">A file cannot be read or is not a font this tool can draw.</exception>
    public static FontSet Load(string? regularPath, string? boldPath)
    {
        if (regularPath is null && boldPath is null)
        {
            return Default;
        }

        var regular = regularPath is null ? null : LoadFile(regularPath);
        return new FontSet(regular, boldPath is null ? regular : LoadFile(boldPath));
    }

    /// <summary>
    /// Finds the first font that has a glyph for <paramref name="codepoint"/>.
    /// </summary>
    /// <param name="codepoint">The Unicode code point.</param>
    /// <param name="bold">Whether to prefer the bold face.</param>
    /// <returns>The font and the glyph index, or <see langword="null"/> when no font has it.</returns>
    public (TrueTypeFont Font, int Glyph, bool IsSymbol)? Find(int codepoint, bool bold)
    {
        var user = bold ? _bold ?? _regular : _regular;
        if (user?.GetGlyphIndex(codepoint) is int own and not 0)
        {
            return (user, own, false);
        }

        var embedded = bold ? EmbeddedBold.Value : EmbeddedRegular.Value;
        if (embedded.GetGlyphIndex(codepoint) is var glyph and not 0)
        {
            return (embedded, glyph, false);
        }

        if (Fallback.Value.GetGlyphIndex(codepoint) is var other and not 0)
        {
            return (Fallback.Value, other, false);
        }

        return Symbols.Value.GetGlyphIndex(codepoint) is var symbol and not 0 ? (Symbols.Value, symbol, true) : null;
    }

    /// <summary>
    /// Finds the color emoji of <paramref name="codepoint"/>.
    /// </summary>
    /// <param name="codepoint">The Unicode code point.</param>
    /// <returns>The font and its colored layers, or <see langword="null"/> when it is not an emoji.</returns>
    public (TrueTypeFont Font, int Glyph, IReadOnlyList<ColorLayer> Layers)? FindEmoji(int codepoint)
    {
        var font = Emoji.Value;
        var glyph = font.GetGlyphIndex(codepoint);
        return glyph != 0 && font.GetColorLayers(glyph) is { } layers ? (font, glyph, layers) : null;
    }

    /// <summary>
    /// Returns the colors of <see cref="FrameColorScheme.Default"/> with the cell size of the primary font at
    /// <paramref name="fontSize"/> pixels.
    /// </summary>
    /// <param name="fontSize">The font size in pixels.</param>
    /// <returns>The scheme.</returns>
    public FrameColorScheme Scheme(int fontSize)
    {
        var font = Primary;
        var scale = (float)fontSize / font.UnitsPerEm;
        var width = Math.Max(1, (int)MathF.Round(font.AdvanceWidth * scale));
        var height = Math.Max(1, (int)MathF.Round(fontSize * LineHeight));

        // The font's own line is centered in the cell, and the baseline moves with it.
        var line = (font.Ascender - font.Descender) * scale;
        var baseline = (int)MathF.Round(((height - line) / 2) + (font.Ascender * scale));
        return FrameColorScheme.Default with
        {
            CellWidth = width,
            CellHeight = height,
            FontSize = fontSize,
            BaselineOffset = baseline,
        };
    }

    private static TrueTypeFont LoadResource(string name)
    {
        using var stream = typeof(FontSet).Assembly.GetManifestResourceStream("RazorConsole.Cli.Imaging." + name)
            ?? throw new InvalidOperationException($"The font '{name}' is not embedded.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return new TrueTypeFont(memory.ToArray());
    }

    private static TrueTypeFont LoadFile(string path)
    {
        try
        {
            var data = File.ReadAllBytes(path);
            // A TrueType file starts with version 1.0 or "true"; CFF fonts and collections start otherwise.
            if (!data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0, 1, 0, 0]) && !data.AsSpan().StartsWith("true"u8))
            {
                throw new InvalidDataException("only TrueType (.ttf) files with glyf outlines are supported, not CFF fonts or collections.");
            }

            return new TrueTypeFont(data);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or IndexOutOfRangeException or NotSupportedException)
        {
            throw new DiagnosticsProtocolException(DiagnosticsErrorCodes.Usage, $"Cannot use the font '{path}': {ex.Message}", ex);
        }
    }
}
