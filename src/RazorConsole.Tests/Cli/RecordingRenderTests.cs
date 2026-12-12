// Copyright (c) RazorConsole. All rights reserved.

using System.Text;
using System.Text.Json;
using RazorConsole.Cli.Imaging;
using RazorConsole.Cli.Operations;
using RazorConsole.Core.Diagnostics.Protocol;

namespace RazorConsole.Tests.Cli;

/// <summary>
/// Drawing recordings: the asciicast reader, the GIF encoder, the MP4 writer and the renderer that joins them.
/// </summary>
public sealed class RecordingRenderTests : IDisposable
{
    private static readonly CastPlayback Playback = new(1, null, 30, TimeSpan.FromSeconds(3));

    private readonly string _directory = Directory.CreateTempSubdirectory("rc-render-").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Gif_KeepsExactColors_AndStoresOnlyWhatChanged()
    {
        const int Width = 40;
        const int Height = 30;
        var random = new Random(1);
        var first = new byte[Width * Height * 3];
        for (var i = 0; i < first.Length; i += 3)
        {
            var color = (byte)(random.Next(6) * 40);
            first[i] = color;
            first[i + 1] = (byte)(255 - color);
        }

        var second = first.ToArray();
        second[((5 * Width) + 7) * 3] = 9;
        second[((8 * Width) + 20) * 3] = 9;

        using var stream = new MemoryStream();
        var gif = new GifEncoder(stream, Width, Height);
        gif.AddFrame(first, TimeSpan.FromSeconds(0.5));
        gif.AddFrame(first, TimeSpan.FromSeconds(0.5));
        gif.AddFrame(second, TimeSpan.FromSeconds(1));
        gif.Finish();

        var decoded = DecodeGif(stream.ToArray());
        decoded.Frames.Count.ShouldBe(2);
        decoded.Frames[0].Delay.ShouldBe(100);
        decoded.Frames[0].Pixels.ShouldBe(first);
        decoded.Frames[1].Delay.ShouldBe(100);
        decoded.Frames[1].Area.ShouldBe((7, 5, 14, 4));
        decoded.Frames[1].Pixels.ShouldBe(second);
    }

    [Fact]
    public void Gif_LargeNoisyPicture_SurvivesAFullCodeTable_AndReducesItsColors()
    {
        const int Side = 200;
        var random = new Random(2);
        var picture = new byte[Side * Side * 3];
        random.NextBytes(picture);

        using var stream = new MemoryStream();
        var gif = new GifEncoder(stream, Side, Side);
        gif.AddFrame(picture, TimeSpan.FromSeconds(1));
        gif.Finish();

        var decoded = DecodeGif(stream.ToArray()).Frames.ShouldHaveSingleItem();
        var error = decoded.Pixels.Zip(picture, static (a, b) => Math.Abs(a - b)).Average();
        error.ShouldBeLessThan(40);
    }

    [Theory]
    [InlineData(2, """{"version":2,"width":10,"height":2}""", "[0.5,\"o\",\"a\"]", "[1.5,\"o\",\"b\"]")]
    [InlineData(3, """{"version":3,"term":{"cols":10,"rows":2}}""", "[0.5,\"o\",\"a\"]", "[1.0,\"o\",\"b\"]")]
    public void Cast_ReadsBothVersions(int version, string header, string first, string second)
    {
        var cast = CastRecording.Parse($"{header}\n# comment\n{first}\n{second}\n[0,\"i\",\"x\"]\n");

        cast.Width.ShouldBe(10);
        cast.Height.ShouldBe(2);
        cast.Events.Select(static item => item.Output).ShouldBe(["a", "b"], $"version {version}");
        cast.Events[1].At.ShouldBe(TimeSpan.FromSeconds(1.5));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a cast")]
    [InlineData("""{"version":1,"width":10,"height":2}""")]
    [InlineData("""{"version":2,"width":100000,"height":100000}""")]
    [InlineData("{\"version\":2,\"width\":10,\"height\":2}\n[oops")]
    [InlineData("{\"version\":2,\"width\":10,\"height\":2}\n[1,\"r\",\"big\"]")]
    public void Cast_RejectsWhatItCannotDraw(string text)
        => Should.Throw<FormatException>(() => CastRecording.Parse(text));

    [Fact]
    public void Playback_CutsPauses_SpeedsUp_MergesEqualScreens_AndHoldsTheLast()
    {
        var cast = CastRecording.Parse(
            """
            {"version":2,"width":10,"height":2}
            [0,"o","a"]
            [0.001,"o","b"]
            [1,"o","\u001b[1;1Hab"]
            [61,"o","c"]
            """);

        var pictures = cast.Play(Playback with { IdleLimit = TimeSpan.FromSeconds(4), Speed = 2 }).ToList();

        // "ab" appears at once, is rewritten unchanged, and the minute of nothing becomes four seconds at double speed.
        pictures.Count.ShouldBe(2);
        pictures[0].Duration.ShouldBe(TimeSpan.FromSeconds(2.5));
        pictures[1].Duration.ShouldBe(TimeSpan.FromSeconds(3));
        pictures[1].Cells[0][2].Text.ShouldBe("c");
    }

    [Fact]
    public void Playback_DrawsEveryPictureOnTheLargestSizeOfTheRecording()
    {
        var cast = CastRecording.Parse(
            """
            {"version":2,"width":4,"height":1}
            [0,"o","a"]
            [1,"r","6x2"]
            [2,"o","b"]
            """);

        var pictures = cast.Play(Playback).ToList();

        pictures.ShouldAllBe(picture => picture.Cells.Length == 2 && picture.Cells[0].Length == 6);
    }

    [Fact]
    public async Task Render_WritesAGif_OfTheCellsTimesTheCellSize()
    {
        var cast = WriteCast();
        var output = Path.Combine(_directory, "out.gif");

        var result = await RecordingRenderer.RenderAsync(cast, output, RecordFormat.Gif, new RenderOptions(), Token);

        result.PixelWidth.ShouldBe(20 * 9);
        result.PixelHeight.ShouldBe(3 * 18);
        result.Frames.ShouldBe(2);
        var decoded = DecodeGif(await File.ReadAllBytesAsync(output, Token));
        (decoded.Width, decoded.Height).ShouldBe((180, 54));
        decoded.Frames.Count.ShouldBe(2);
        Directory.GetFiles(_directory, "*.tmp").ShouldBeEmpty();
    }

    [Fact]
    public async Task Render_WritesAnMp4_WhenFfmpegIsInstalled()
    {
        Assert.SkipUnless(FfmpegVideoWriter.Find() is not null, "ffmpeg is not installed.");
        var output = Path.Combine(_directory, "out.mp4");

        var result = await RecordingRenderer.RenderAsync(WriteCast(), output, RecordFormat.Mp4, new RenderOptions(Fps: 10), Token);

        result.Frames.ShouldBe(40);
        var bytes = await File.ReadAllBytesAsync(output, Token);
        Encoding.ASCII.GetString(bytes, 4, 4).ShouldBe("ftyp");
    }

    [Fact]
    public async Task Render_SaysWhatIsWrong()
    {
        var cast = WriteCast();
        var output = Path.Combine(_directory, "out.mp4");

        var ffmpeg = await Should.ThrowAsync<DiagnosticsProtocolException>(
            () => RecordingRenderer.RenderAsync(cast, output, RecordFormat.Mp4, new RenderOptions(FfmpegPath: Path.Combine(_directory, "none")), Token));
        ffmpeg.Code.ShouldBe(DiagnosticsErrorCodes.FfmpegNotFound);

        var font = await Should.ThrowAsync<DiagnosticsProtocolException>(
            () => RecordingRenderer.RenderAsync(cast, output, RecordFormat.Gif, new RenderOptions(FontPath: cast), Token));
        font.Message.ShouldContain("TrueType");

        var missing = await Should.ThrowAsync<DiagnosticsProtocolException>(
            () => RecordingRenderer.RenderAsync(Path.Combine(_directory, "no.cast"), output, RecordFormat.Gif, new RenderOptions(), Token));
        missing.Code.ShouldBe(DiagnosticsErrorCodes.Usage);
        File.Exists(output).ShouldBeFalse();
    }

    private string WriteCast()
    {
        var path = Path.Combine(_directory, "in.cast");
        var lines = new[]
        {
            """{"version":2,"width":20,"height":3}""",
            JsonSerializer.Serialize(new object[] { 0, "o", "\u001b[44mhello\u001b[0m" }),
            JsonSerializer.Serialize(new object[] { 1, "o", "\r\nworld" }),
        };
        File.WriteAllText(path, string.Join('\n', lines));
        return path;
    }

    // A reader for the GIFs the encoder writes; each frame is returned as the whole picture it leaves on screen.
    private static DecodedGif DecodeGif(byte[] gif)
    {
        Encoding.ASCII.GetString(gif, 0, 6).ShouldBe("GIF89a");
        var width = gif[6] | (gif[7] << 8);
        var height = gif[8] | (gif[9] << 8);
        var screen = new byte[width * height * 3];
        var frames = new List<DecodedFrame>();
        var delay = 0;
        var transparent = -1;
        var position = 13;
        while (gif[position] != 0x3B)
        {
            if (gif[position] == 0x21)
            {
                if (gif[position + 1] == 0xF9)
                {
                    transparent = (gif[position + 3] & 1) != 0 ? gif[position + 6] : -1;
                    delay = gif[position + 4] | (gif[position + 5] << 8);
                }

                position += 2;
                ReadBlocks(gif, ref position);
                continue;
            }

            gif[position].ShouldBe((byte)0x2C);
            var area = (
                X: gif[position + 1] | (gif[position + 2] << 8),
                Y: gif[position + 3] | (gif[position + 4] << 8),
                Width: gif[position + 5] | (gif[position + 6] << 8),
                Height: gif[position + 7] | (gif[position + 8] << 8));
            var colors = 2 << (gif[position + 9] & 7);
            var palette = gif.AsSpan(position + 10, colors * 3).ToArray();
            position += 10 + (colors * 3);
            var minimumCodeSize = gif[position++];
            var pixels = Decompress(ReadBlocks(gif, ref position), minimumCodeSize);
            pixels.Count.ShouldBe(area.Width * area.Height);
            for (var i = 0; i < pixels.Count; i++)
            {
                if (pixels[i] != transparent)
                {
                    var at = (((area.Y + (i / area.Width)) * width) + area.X + (i % area.Width)) * 3;
                    Array.Copy(palette, pixels[i] * 3, screen, at, 3);
                }
            }

            frames.Add(new DecodedFrame(area, delay, screen.ToArray()));
        }

        return new DecodedGif(width, height, frames);
    }

    private static byte[] ReadBlocks(byte[] gif, ref int position)
    {
        var data = new List<byte>();
        while (gif[position] != 0)
        {
            data.AddRange(gif.AsSpan(position + 1, gif[position]));
            position += gif[position] + 1;
        }

        position++;
        return [.. data];
    }

    private static List<byte> Decompress(byte[] data, int minimumCodeSize)
    {
        var clear = 1 << minimumCodeSize;
        var codeSize = minimumCodeSize + 1;
        var table = new List<byte[]>();
        var output = new List<byte>();
        byte[]? previous = null;
        var bit = 0;
        while (true)
        {
            var code = 0;
            for (var i = 0; i < codeSize; i++, bit++)
            {
                code |= ((data[bit / 8] >> (bit % 8)) & 1) << i;
            }

            if (code == clear)
            {
                table = [.. Enumerable.Range(0, clear + 2).Select(static value => new[] { (byte)value })];
                codeSize = minimumCodeSize + 1;
                previous = null;
                continue;
            }

            if (code == clear + 1)
            {
                return output;
            }

            code.ShouldBeLessThanOrEqualTo(table.Count);
            var entry = code < table.Count ? table[code] : [.. previous!, previous![0]];
            output.AddRange(entry);
            if (previous is not null && table.Count < 4096)
            {
                table.Add([.. previous, entry[0]]);
                if (table.Count == 1 << codeSize && codeSize < 12)
                {
                    codeSize++;
                }
            }

            previous = entry;
        }
    }

    private sealed record DecodedGif(int Width, int Height, IReadOnlyList<DecodedFrame> Frames);

    private sealed record DecodedFrame((int X, int Y, int Width, int Height) Area, int Delay, byte[] Pixels);
}
