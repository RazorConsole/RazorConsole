// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Testing;

namespace RazorConsole.Tests.E2E;

/// <summary>
/// The real <c>razorconsole dev</c> in a pseudoterminal: the dev console, the app in its place, and the way back.
/// </summary>
[Trait("Category", "E2E")]
public sealed class DevEndToEndTests
{
    private const int TestTimeoutMs = 120_000;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeoutMs)]
    public async Task ShowApp_HandsOverTheTerminal_AndTakesItBack()
    {
        await using var cli = CliE2E.Create();
        var options = new PtyTerminalOptions
        {
            FileName = "dotnet",
            Arguments = { CliE2E.CliPath, "dev", "--no-ui", "--dll", CliE2E.PtyAppPath, "-s", "app", "--", "diag" },
            Width = 90,
            Height = 20,
        };
        options.Environment["RAZORCONSOLE_CLI_HOME"] = cli.Home;
        await using var terminal = await PtyTerminal.StartAsync(options, Token);
        await terminal.WaitForTextAsync("started (pid", Patience, Token);

        await terminal.TypeAsync("v", Token);
        var app = await terminal.WaitForTextAsync("clicked: 0", Patience, Token);
        app.ScreenText.ShouldNotContain("[q] quit");
        var row = app.ScreenText.Split('\n').ToList().FindIndex(static line => line.Contains("Save", StringComparison.Ordinal));
        await terminal.ClickAsync(2, row, Token);
        await terminal.WaitForTextAsync("clicked: 1", Patience, Token);

        await terminal.SendTerminalInputAsync("\u001d", Token);
        await terminal.WaitForTextAsync("[q] quit", Patience, Token);

        // Ctrl+C belongs to the app while it has the terminal, and the end of the app brings the dev console back.
        await terminal.TypeAsync("v", Token);
        await terminal.WaitForTextAsync("clicked: 1", Patience, Token);
        await terminal.SendTerminalInputAsync("\u0003", Token);
        await terminal.WaitForTextAsync("it starts again on the next change", Patience, Token);

        await terminal.TypeAsync("q", Token);
        (await terminal.WaitForExitAsync(Patience, Token)).ShouldBe(0);

        // The last output can arrive after the process has ended.
        (await terminal.WaitForTextAsync("stopped app", Patience, Token)).CursorVisible.ShouldBeTrue();
    }
}
