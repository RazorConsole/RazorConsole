// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Testing;
using RazorConsole.Tests.Integration.Fixtures;

namespace RazorConsole.Tests.Integration;

public sealed class TextInputSubmitTests
{
    [Fact]
    public async Task TextTypedAfterTheAppClearsTheInput_StartsEmpty()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var terminal = await StartAsync(string.Empty, ct);

        await terminal.TypeAsync("one", ct);
        await terminal.SendKeyAsync(ConsoleKey.Enter, cancellationToken: ct);
        await terminal.WaitForTextAsync("items=<one>", cancellationToken: ct);
        await terminal.TypeAsync("two", ct);
        await terminal.WaitForTextAsync("│two│", cancellationToken: ct);
        await terminal.SendKeyAsync(ConsoleKey.Enter, cancellationToken: ct);

        await terminal.WaitForTextAsync("items=<one,two>", cancellationToken: ct);
    }

    [Fact]
    public async Task TextTypedAfterTheAppReplacesTheInput_ContinuesTheNewText()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var terminal = await StartAsync("> ", ct);

        await terminal.TypeAsync("one", ct);
        await terminal.SendKeyAsync(ConsoleKey.Enter, cancellationToken: ct);
        await terminal.WaitForTextAsync("items=<one>", cancellationToken: ct);
        await terminal.TypeAsync("two", ct);
        await terminal.WaitForTextAsync("│> two│", cancellationToken: ct);
        await terminal.SendKeyAsync(ConsoleKey.Backspace, cancellationToken: ct);

        await terminal.WaitForTextAsync("│> tw│", cancellationToken: ct);
    }

    [Fact]
    public async Task EnterAfterTheAppClearsTheInput_SubmitsNoOldText()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var terminal = await StartAsync(string.Empty, ct);

        await terminal.TypeAsync("one", ct);
        await terminal.SendKeyAsync(ConsoleKey.Enter, cancellationToken: ct);
        await terminal.WaitForTextAsync("items=<one>", cancellationToken: ct);
        await terminal.SendKeyAsync(ConsoleKey.Enter, cancellationToken: ct);

        await terminal.WaitForTextAsync("items=<one,>", cancellationToken: ct);
        terminal.CurrentFrame.ScreenText.ShouldNotContain("│one│");
    }

    [Fact]
    public async Task TextTypedAfterTheAppClearsTheInput_StartsEmpty_WhenTextWasDeletedBefore()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var terminal = await StartAsync(string.Empty, ct);

        await terminal.TypeAsync("x", ct);
        await terminal.SendKeyAsync(ConsoleKey.Backspace, cancellationToken: ct);
        await terminal.TypeAsync("x", ct);
        await terminal.SendKeyAsync(ConsoleKey.Enter, cancellationToken: ct);
        await terminal.WaitForTextAsync("items=<x>", cancellationToken: ct);
        await terminal.TypeAsync("y", ct);
        await terminal.SendKeyAsync(ConsoleKey.Enter, cancellationToken: ct);

        await terminal.WaitForTextAsync("items=<x,y>", cancellationToken: ct);
    }

    private static Task<HeadlessTerminal> StartAsync(string afterSubmit, CancellationToken cancellationToken)
        => HeadlessTerminal.StartAsync<SubmitTextInputHost>(
            new HeadlessTerminalOptions
            {
                Width = 30,
                Height = 5,
                Parameters = new Dictionary<string, object?> { [nameof(SubmitTextInputHost.AfterSubmit)] = afterSubmit },
            },
            cancellationToken);
}
