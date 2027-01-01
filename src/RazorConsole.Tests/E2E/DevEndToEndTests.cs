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

    [Fact(Timeout = TestTimeoutMs)]
    public async Task SavedComponent_UpdatesTheRunningApp_WhichKeepsItsState()
    {
        await using var cli = CliE2E.Create();
        var project = CreateProject(cli.Home + "-app");
        var component = Path.Combine(project, "Hello.razor");
        try
        {
            var options = new PtyTerminalOptions
            {
                FileName = "dotnet",
                Arguments = { CliE2E.CliPath, "dev", "--no-ui", "--project", project, "-s", "app" },
                Width = 90,
                Height = 20,
            };
            options.Environment["RAZORCONSOLE_CLI_HOME"] = cli.Home;
            await using var terminal = await PtyTerminal.StartAsync(options, Token);
            await terminal.WaitForTextAsync("started (pid", Patience, Token);
            await cli.RunAsync("keys", "-s", "app", "Enter");
            var before = await cli.RunAsync("wait", "-s", "app", "--text", "first presses: 1");
            before.ExitCode.ShouldBe(0, before.Describe());

            await File.WriteAllTextAsync(component, (await File.ReadAllTextAsync(component, Token)).Replace("first", "second", StringComparison.Ordinal), Token);
            await terminal.WaitForTextAsync("applied in", Patience, Token);

            var after = await cli.RunAsync("wait", "-s", "app", "--text", "second presses: 1");
            after.ExitCode.ShouldBe(0, after.Describe());

            // The recording has the screen before the change and after it.
            var cast = Path.Combine(project, "dev.cast");
            var saved = await cli.RunAsync("record", "save", "-s", "app", "--last", "5m", "-o", cast);
            saved.ExitCode.ShouldBe(0, saved.Describe());
            var recording = await File.ReadAllTextAsync(cast, Token);
            recording.ShouldContain("first");
            recording.ShouldContain("second");

            await terminal.TypeAsync("q", Token);
            (await terminal.WaitForExitAsync(Patience, Token)).ShouldBe(0);
        }
        finally
        {
            Directory.Delete(project, recursive: true);
        }
    }

    // A small app outside the repository. It uses the libraries next to the PtyApp, so only its own code is built.
    private static string CreateProject(string directory)
    {
        var libraries = Path.GetDirectoryName(CliE2E.PtyAppPath)!;
        Directory.CreateDirectory(directory);
        void Write(string name, string text) => File.WriteAllText(Path.Combine(directory, name), text);

        Write("Hello.csproj", $"""
            <Project Sdk="Microsoft.NET.Sdk.Razor">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net{Environment.Version.ToString(2)}</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
              </PropertyGroup>
              <ItemGroup>
                <Reference Include="{libraries}/*.dll" Exclude="{CliE2E.PtyAppPath}" />
              </ItemGroup>
            </Project>
            """);
        Write("Program.cs", """
            using Microsoft.Extensions.Hosting;
            using RazorConsole.Core;

            var builder = Host.CreateApplicationBuilder(args);
            builder.UseRazorConsole<Hello.Hello>();
            await builder.Build().RunAsync();
            """);
        Write("Hello.razor", """
            @using Microsoft.AspNetCore.Components.Web
            @using RazorConsole.Components

            <TextButton Content="@($"first presses: {_presses}")" OnClick="@(() => { _presses++; })" />

            @code {
                private int _presses;
            }
            """);
        return directory;
    }
}
