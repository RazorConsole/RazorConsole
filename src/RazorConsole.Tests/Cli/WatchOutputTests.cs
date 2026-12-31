// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Cli.Dev;
using RazorConsole.Core.Rendering;

namespace RazorConsole.Tests.Cli;

public sealed class WatchOutputTests
{
    // What dotnet watch of SDK 11 prints.
    private const string FirstBuild = """
        dotnet watch 🔥 Hot reload enabled. For a list of supported edits, see https://aka.ms/dotnet/hot-reload.
          Determining projects to restore...
          app -> /src/app/bin/Debug/net10.0/app.dll

        Build succeeded.
            0 Error(s)

        Time Elapsed 00:00:00.14
        dotnet watch ⌚ Loading projects ...
        dotnet watch ⌚ Waiting for changes

        """;

    private static readonly WatchEvent Built = new(WatchEventKind.Built, string.Empty);

    [Fact]
    public void Update_IsReported_AndTheBuildIsNot()
    {
        Read(FirstBuild, """
            dotnet watch ⌚ File updated: ./Counter.razor
            dotnet watch 🔥 C# and Razor changes applied in 273ms.

            """).ShouldBe([
            Built,
            new WatchEvent(WatchEventKind.Changed, "./Counter.razor"),
            new WatchEvent(WatchEventKind.Applied, "273ms"),
        ]);
    }

    [Fact]
    public void CompilationErrors_AreKeptTogether()
    {
        Read(FirstBuild, """
            dotnet watch 🔥 Unable to apply changes due to compilation errors.
            dotnet watch ❌ /src/app/Counter.razor(11,37): error CS0103: The name 'a' does not exist
            dotnet watch ❌ /src/app/Counter.razor(12,37): error CS0103: The name 'b' does not exist

            """).ShouldBe([
            Built,
            new WatchEvent(
                WatchEventKind.CompilationFailed,
                "Counter.razor(11,37): error CS0103: The name 'a' does not exist\nCounter.razor(12,37): error CS0103: The name 'b' does not exist"),
        ]);
    }

    [Fact]
    public void Restart_DoesNotReportTheReplacedAppAsExited()
    {
        Read(FirstBuild, """
            dotnet watch 🔥 Restart is needed to apply the changes.
            dotnet watch ⌚ [app (net10.0)] Exited

            """ + FirstBuild + """
            dotnet watch ⌚ [app (net10.0)] Exited

            """).ShouldBe([
            Built,
            new WatchEvent(WatchEventKind.Restarting, string.Empty),
            Built,
            new WatchEvent(WatchEventKind.AppExited, "Exited"),
        ]);
    }

    [Fact]
    public void FailedBuild_IsReportedOnce()
    {
        Read("""
            /src/app/Counter.razor(4,9): error CS0246: No such type [/src/app/app.csproj]

            Build FAILED.

            /src/app/Counter.razor(4,9): error CS0246: No such type [/src/app/app.csproj]
                1 Error(s)

            Time Elapsed 00:00:00.14
            dotnet watch ⌚ Fix the error to continue or press Ctrl+C to exit.

            """).ShouldBe([new WatchEvent(WatchEventKind.BuildFailed, "Counter.razor(4,9): error CS0246: No such type")]);
    }

    [Fact]
    public void AppOutput_IsReported_AlsoWhenALineArrivesInPieces()
    {
        Read(FirstBuild, "hel", "lo\n").ShouldBe([Built, new WatchEvent(WatchEventKind.AppOutput, "hello")]);
    }

    [Theory]
    [InlineData("80x24", 80, 24)]
    [InlineData("0x24", null, null)]
    [InlineData("80", null, null)]
    [InlineData("-1x24", null, null)]
    [InlineData(null, null, null)]
    public void RemoteTerminal_ReadsItsSize(string? value, int? width, int? height)
        => (RemoteTerminal.Parse(value)?.Size).ShouldBe(width is null ? (TerminalSize?)null : new TerminalSize(width.Value, height!.Value));

    private static List<WatchEvent> Read(params string[] output)
    {
        var watch = new WatchOutput("/src/app".Replace('/', Path.DirectorySeparatorChar));
        return [.. output.SelectMany(part => watch.Read(part.ReplaceLineEndings("\n").Replace("/src/app/", $"/src/app/".Replace('/', Path.DirectorySeparatorChar), StringComparison.Ordinal)))];
    }
}
