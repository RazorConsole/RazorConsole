// Copyright (c) RazorConsole. All rights reserved.

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using RazorConsole.Core.Diagnostics.Protocol;

namespace RazorConsole.Cli.Imaging;

/// <summary>
/// Writes an H.264 MP4 by sending raw pictures to <c>ffmpeg</c>, which the user installs: an H.264 encoder cannot be
/// part of this tool.
/// </summary>
internal sealed class FfmpegVideoWriter : IAsyncDisposable
{
    public const string PathEnvironmentVariable = "RAZORCONSOLE_FFMPEG";

    private const int ErrorTailLength = 2000;

    private readonly Process _process;
    private readonly Task<string> _errors;
    private readonly int _fps;
    private double _elapsed;

    private FfmpegVideoWriter(Process process, int fps)
    {
        _process = process;
        _fps = fps;
        _errors = process.StandardError.ReadToEndAsync();
    }

    /// <summary>
    /// Gets how many pictures the video holds so far.
    /// </summary>
    public int Frames { get; private set; }

    /// <summary>
    /// Finds <c>ffmpeg</c>: the given path, else <c>RAZORCONSOLE_FFMPEG</c>, else the first one on the PATH.
    /// </summary>
    /// <param name="path">The path the user gave.</param>
    /// <returns>The full path, or <see langword="null"/> when there is none.</returns>
    public static string? Find(string? path = null)
    {
        path ??= Environment.GetEnvironmentVariable(PathEnvironmentVariable) is { Length: > 0 } configured ? configured : null;
        if (path is not null)
        {
            return File.Exists(path) ? Path.GetFullPath(path) : null;
        }

        var name = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            // A relative entry would run whatever the current directory holds.
            if (Path.IsPathFullyQualified(directory) && File.Exists(Path.Combine(directory, name)))
            {
                return Path.Combine(directory, name);
            }
        }

        return null;
    }

    /// <summary>
    /// Returns the error of a missing <c>ffmpeg</c>.
    /// </summary>
    /// <param name="path">The path the user gave.</param>
    /// <returns>The exception to throw.</returns>
    public static DiagnosticsProtocolException NotFound(string? path)
        => new(
            DiagnosticsErrorCodes.FfmpegNotFound,
            (path is null ? "MP4 needs ffmpeg, and there is none on the PATH." : $"There is no ffmpeg at '{path}'.")
                + $" Install it (https://ffmpeg.org/download.html), pass --ffmpeg or set {PathEnvironmentVariable}; GIF needs nothing.");

    /// <summary>
    /// Starts <c>ffmpeg</c>.
    /// </summary>
    /// <param name="ffmpeg">The full path of <c>ffmpeg</c>.</param>
    /// <param name="output">The file to write.</param>
    /// <param name="width">The width of the pictures.</param>
    /// <param name="height">The height of the pictures.</param>
    /// <param name="fps">The frame rate of the video.</param>
    /// <returns>The writer.</returns>
    public static FfmpegVideoWriter Start(string ffmpeg, string output, int width, int height, int fps)
    {
        var start = new ProcessStartInfo(ffmpeg)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        string[] arguments =
        [
            "-y", "-loglevel", "error",
            "-f", "rawvideo", "-pix_fmt", "rgb24",
            "-s", string.Create(CultureInfo.InvariantCulture, $"{width}x{height}"),
            "-r", fps.ToString(CultureInfo.InvariantCulture),
            "-i", "pipe:0",
            // 4:2:0, which every player reads, needs even sides.
            "-vf", "pad=ceil(iw/2)*2:ceil(ih/2)*2",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-movflags", "+faststart",
            "-f", "mp4", output,
        ];
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        try
        {
            var process = Process.Start(start) ?? throw new InvalidOperationException("ffmpeg did not start.");
            return new FfmpegVideoWriter(process, fps);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            throw new DiagnosticsProtocolException(DiagnosticsErrorCodes.FfmpegNotFound, $"Cannot run '{ffmpeg}': {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Adds a picture that stays on screen for <paramref name="duration"/>.
    /// </summary>
    /// <param name="rgb">The picture, three bytes for each pixel.</param>
    /// <param name="duration">How long it shows.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task.</returns>
    public async Task AddFrameAsync(ReadOnlyMemory<byte> rgb, TimeSpan duration, CancellationToken cancellationToken)
    {
        // The video has a fixed rate, so the picture repeats; rounding against the total keeps the length.
        _elapsed += duration.TotalSeconds;
        var count = Math.Max(1, (int)Math.Round(_elapsed * _fps) - Frames);
        try
        {
            for (var i = 0; i < count; i++)
            {
                await _process.StandardInput.BaseStream.WriteAsync(rgb, cancellationToken).ConfigureAwait(false);
                Frames++;
            }
        }
        catch (IOException)
        {
            // ffmpeg closed its input: FinishAsync reports why.
            await FinishAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Ends the input and waits for the file.
    /// </summary>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>A task.</returns>
    public async Task FinishAsync(CancellationToken cancellationToken)
    {
        try
        {
            _process.StandardInput.Close();
        }
        catch (IOException)
        {
            // Already broken: the exit code says what happened.
        }

        await _process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        if (_process.ExitCode != 0)
        {
            var errors = (await _errors.ConfigureAwait(false)).Trim();
            var tail = new StringBuilder(errors.Length > ErrorTailLength ? errors[^ErrorTailLength..] : errors);
            throw new DiagnosticsProtocolException(DiagnosticsErrorCodes.Internal, $"ffmpeg failed with exit code {_process.ExitCode}: {tail}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                await _process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // It ended on its own.
        }

        _process.Dispose();
    }
}
