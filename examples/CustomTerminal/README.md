# Custom Terminal Example

A RazorConsole app shown through a terminal backend of its own instead of the console. `PlainTextTerminal` implements `ITerminal` for places without a terminal, such as CI logs or a pipe:

- **Output:** prints the screen as plain text whenever its text changes, under a `── frame N ──` header.
- **Input:** reads input a line at a time. The characters of a line arrive together, a tab is the Tab key, and the end of the line is Enter. The app stops when the input ends.
- **Actions:** prints what a component copies or opens instead of using the clipboard or a browser.

`Program.cs` registers it after `UseRazorConsole`, which replaces the console backend:

```csharp
hostBuilder.ConfigureServices(services => services.AddSingleton<ITerminal, PlainTextTerminal>());
```

## Running the Example

From the repository root, type into it:

```bash
dotnet run --project examples/CustomTerminal
```

Or pipe the input in. This types `Ada` into the name input, presses Tab to move the focus to the button, and presses Enter to click it:

```bash
printf 'Ada\n\t\n' | dotnet run --project examples/CustomTerminal
```

See [Terminal Backends](https://razorconsole.com/docs/terminal-backends/) for the `ITerminal` interface.
