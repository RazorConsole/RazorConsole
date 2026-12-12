// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Cli.Imaging;
using RazorConsole.Core.Diagnostics.Imaging;
using RazorConsole.Core.Diagnostics.Protocol;

namespace RazorConsole.Cli.Operations;

/// <summary>
/// The <c>data</c> of a recording drawn as a GIF or MP4.
/// </summary>
/// <param name="Action"><c>stop</c>, <c>save</c> or <c>render</c>.</param>
/// <param name="Path">The GIF or MP4.</param>
/// <param name="Cast">The asciicast file it was drawn from.</param>
/// <param name="Format"><c>gif</c> or <c>mp4</c>.</param>
/// <param name="DurationSeconds">How long it plays.</param>
/// <param name="PixelWidth">The width in pixels.</param>
/// <param name="PixelHeight">The height in pixels.</param>
/// <param name="Frames">How many frames the file holds.</param>
/// <param name="Bytes">The size of the file.</param>
/// <param name="Recording">Whether a recording is running now.</param>
/// <param name="Truncated">Whether the recording stopped growing at its size limit, so it ends before the session did.</param>
internal sealed record RenderResult(
    string Action,
    string Path,
    string Cast,
    string Format,
    double DurationSeconds,
    int PixelWidth,
    int PixelHeight,
    int Frames,
    long Bytes,
    bool Recording,
    bool Truncated);

/// <summary>
/// Draws an asciicast file as a GIF or an MP4.
/// </summary>
internal static class RecordingRenderer
{
    private const long MaximumPixels = 16_000_000;

    /// <summary>
    /// Checks what can be checked before a recording is stopped: the fonts, and that <c>ffmpeg</c> is there for MP4.
    /// </summary>
    /// <param name="format">The format to draw.</param>
    /// <param name="options">The drawing options.</param>
    /// <exception cref="DiagnosticsProtocolException">Drawing would fail.</exception>
    public static void Check(RecordFormat format, RenderOptions options)
    {
        _ = FontSet.Load(options.FontPath, options.BoldFontPath);
        if (format == RecordFormat.Mp4 && FfmpegVideoWriter.Find(options.FfmpegPath) is null)
        {
            throw FfmpegVideoWriter.NotFound(options.FfmpegPath);
        }
    }

    /// <summary>
    /// Draws <paramref name="castPath"/> into <paramref name="outputPath"/>.
    /// </summary>
    /// <param name="castPath">The asciicast file.</param>
    /// <param name="outputPath">The file to write.</param>
    /// <param name="format">GIF or MP4.</param>
    /// <param name="options">The drawing options.</param>
    /// <param name="cancellationToken">Cancels the drawing.</param>
    /// <returns>What was written; <see cref="RenderResult.Action"/> is <c>render</c>.</returns>
    public static async Task<RenderResult> RenderAsync(string castPath, string outputPath, RecordFormat format, RenderOptions options, CancellationToken cancellationToken)
    {
        CastRecording cast;
        try
        {
            cast = CastRecording.Parse(await File.ReadAllTextAsync(castPath, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or NotSupportedException)
        {
            throw new DiagnosticsProtocolException(DiagnosticsErrorCodes.Usage, $"Cannot read the recording '{castPath}': {ex.Message}", ex);
        }

        Check(format, options);
        var fonts = FontSet.Load(options.FontPath, options.BoldFontPath);
        var scheme = fonts.Scheme(options.FontSize);
        var width = cast.CanvasWidth * scheme.CellWidth;
        var height = cast.CanvasHeight * scheme.CellHeight;
        if ((long)width * height > MaximumPixels || width > ushort.MaxValue || height > ushort.MaxValue)
        {
            throw new DiagnosticsProtocolException(DiagnosticsErrorCodes.Usage, $"The picture would be {width}x{height} pixels, which is too large; use a smaller --font-size.");
        }

        var playback = new CastPlayback(options.Speed, options.IdleLimit, options.Fps, options.LastFrame);
        var full = Path.GetFullPath(outputPath);

        // Written next to the target and moved over it, so a failure leaves no half-written file.
        var temporary = full + "." + Path.GetRandomFileName() + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            var glyphs = new GlyphRenderer(scheme, fonts);
            var (frames, duration) = format == RecordFormat.Gif
                ? await Task.Run(() => WriteGif(cast, playback, scheme, glyphs, temporary, width, height, cancellationToken), cancellationToken).ConfigureAwait(false)
                : await WriteMp4Async(cast, playback, scheme, glyphs, temporary, width, height, options, cancellationToken).ConfigureAwait(false);
            File.Move(temporary, full, overwrite: true);
            return new RenderResult(
                "render",
                full,
                castPath,
                format.ToString().ToLowerInvariant(),
                duration.TotalSeconds,
                width,
                height,
                frames,
                new FileInfo(full).Length,
                Recording: false,
                Truncated: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new DiagnosticsProtocolException(DiagnosticsErrorCodes.Usage, $"Cannot write '{outputPath}': {ex.Message}", ex);
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    private static (int Frames, TimeSpan Duration) WriteGif(
        CastRecording cast,
        CastPlayback playback,
        FrameColorScheme scheme,
        GlyphRenderer glyphs,
        string path,
        int width,
        int height,
        CancellationToken cancellationToken)
    {
        using var stream = File.Create(path);
        var gif = new GifEncoder(stream, width, height);
        var duration = TimeSpan.Zero;
        foreach (var picture in cast.Play(playback))
        {
            cancellationToken.ThrowIfCancellationRequested();
            gif.AddFrame(Draw(picture, scheme, glyphs).Pixels, picture.Duration);
            duration += picture.Duration;
        }

        gif.Finish();
        return (gif.Frames, duration);
    }

    private static async Task<(int Frames, TimeSpan Duration)> WriteMp4Async(
        CastRecording cast,
        CastPlayback playback,
        FrameColorScheme scheme,
        GlyphRenderer glyphs,
        string path,
        int width,
        int height,
        RenderOptions options,
        CancellationToken cancellationToken)
    {
        var ffmpeg = FfmpegVideoWriter.Find(options.FfmpegPath) ?? throw FfmpegVideoWriter.NotFound(options.FfmpegPath);
        var video = FfmpegVideoWriter.Start(ffmpeg, path, width, height, options.Fps);
        await using (video.ConfigureAwait(false))
        {
            var duration = TimeSpan.Zero;
            foreach (var picture in cast.Play(playback))
            {
                await video.AddFrameAsync(Draw(picture, scheme, glyphs).Pixels, picture.Duration, cancellationToken).ConfigureAwait(false);
                duration += picture.Duration;
            }

            await video.FinishAsync(cancellationToken).ConfigureAwait(false);
            return (video.Frames, duration);
        }
    }

    private static RgbImage Draw(CastPicture picture, FrameColorScheme scheme, GlyphRenderer glyphs)
        => FrameRasterizer.Rasterize(FrameSceneBuilder.Build(picture.Cells, picture.Cursor, scheme), glyphs);

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover temporary file is harmless.
        }
    }
}
