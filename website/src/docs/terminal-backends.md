# Terminal Backends

A RazorConsole app does not write to the console itself. It lays the UI out, paints every frame into a grid of terminal cells, and hands the frame to a **terminal backend**. The backend decides how those cells reach a screen, and it is also where the app's size and input come from.

`UseRazorConsole` uses the console backend, which writes ANSI to the terminal the app runs in. Write your own backend to show an app somewhere else: in a window, over a network connection, in a log, or in a test harness.

## The `ITerminal` interface

```csharp
public interface ITerminal : IAsyncDisposable
{
    TerminalSize Size { get; }
    event Action<TerminalSize>? Resized;
    bool KeepsLastFrameAfterDispose { get; }
    ITerminalInput Input { get; }
    ITerminalActions Actions { get; }
    ValueTask PresentAsync(TerminalFrame frame, CancellationToken cancellationToken = default);
}
```

| Member | What RazorConsole does with it |
| --- | --- |
| `Size` | Lays the app out for this many columns and rows. |
| `Resized` | Lays the app out again for the new size, when `ConsoleAppOptions.EnableTerminalResizing` is on. |
| `PresentAsync` | Called with every frame. The frame holds every cell of the screen. |
| `KeepsLastFrameAfterDispose` | When `false`, a frame requested while the app shuts down is skipped instead of flashing. |
| `Input` | Read for keys and mouse events for as long as the app runs. |
| `Actions` | Given to components that copy text or open links (`ITerminalActions`). |

### Presenting frames

`PresentAsync` gets a `TerminalFrame`: `Width`, `Height`, and a `TerminalCell` at every position. A cell has its `Text` (one grapheme), a `CellStyle` (foreground, background, decorations), and an optional hyperlink `Link`. A wide grapheme, such as CJK text or an emoji, is stored in its first cell, and the cells it covers after that have empty text (`IsContinuation`).

Frames are complete and never change, so a backend can keep the previous frame and draw only the cells that differ. The console backend does exactly that.

RazorConsole calls `PresentAsync` from a single frame loop, one call at a time, so a backend needs no locking of its own. A slow backend slows the frame loop down: frames requested while one is being presented are merged into the next frame instead of piling up. `Sequence` grows with every frame and skips the frames that were merged away.

If `PresentAsync` throws, the error is logged and the next frame is presented as usual. The backend must draw that next frame in full, because it cannot tell how much of the failed frame reached the screen.

To unit-test `PresentAsync` without running an app, build a frame from a `TerminalCanvas`:

```csharp
var canvas = new TerminalCanvas(20, 2);
canvas.Write(0, 0, "Hello");
await backend.PresentAsync(new TerminalFrame(canvas));
```

### Input

`Input.RunAsync` reads the backend's input and posts each event:

- `KeyInputEvent`: one key press.
- `KeyBatchInputEvent`: keys that arrived together, such as a paste. A run of text is typed into the focused input at once.
- `MouseInputEvent`: a mouse event, in zero-based cell coordinates of the frame.

Return `ITerminalInput.None` from a backend without input of its own. `RunAsync` must stop without an exception when its cancellation token is cancelled.

### Disposal

RazorConsole disposes the backend after the last frame, so `DisposeAsync` is where a backend restores the screen (the console backend leaves the alternate screen buffer there). A backend registered with dependency injection may be disposed again by the service provider: make `DisposeAsync` safe to call twice.

## Registering a backend

Register the backend as a singleton **after** `UseRazorConsole`, so it replaces the console backend:

```csharp
var builder = Host.CreateDefaultBuilder(args)
    .UseRazorConsole<App>(configure: hostBuilder =>
    {
        hostBuilder.ConfigureServices(services => services.AddSingleton<ITerminal, PlainTextTerminal>());
    });

await builder.Build().RunAsync();
```

Components that inject `ITerminalActions` get the `Actions` of the registered backend.

## Example: a plain-text terminal

The [CustomTerminal example](https://github.com/RazorConsole/RazorConsole/tree/main/examples/CustomTerminal) shows an app where there is no terminal, such as a CI log or a pipe. It prints the screen as plain text whenever its text changes, reads input a line at a time, and stops when the input ends:

```csharp
internal sealed class PlainTextTerminal(IHostApplicationLifetime lifetime)
    : ITerminal, ITerminalInput, ITerminalActions
{
    private string? _lastScreen;

    public TerminalSize Size { get; } = new(60, 14);

    public event Action<TerminalSize>? Resized { add { } remove { } }

    public bool KeepsLastFrameAfterDispose => true;

    public ITerminalInput Input => this;

    public ITerminalActions Actions => this;

    public ValueTask PresentAsync(TerminalFrame frame, CancellationToken cancellationToken = default)
    {
        var lines = Enumerable.Range(0, frame.Height).Select(row => frame.GetLine(row).TrimEnd());
        var screen = string.Join(Environment.NewLine, lines).TrimEnd();
        if (screen != _lastScreen)
        {
            _lastScreen = screen;
            Console.Out.WriteLine($"── frame {frame.Sequence} ──");
            Console.Out.WriteLine(screen);
        }

        return ValueTask.CompletedTask;
    }

    public async Task RunAsync(Action<TerminalInputEvent> post, CancellationToken cancellationToken)
    {
        // Each line is typed at once and ends with Enter; see the example for the full version.
    }

    public void Copy(string text) => Console.Out.WriteLine($"[copied] {text}");

    public void OpenLink(string link) => Console.Out.WriteLine($"[link] {link}");

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
```

Run it with input from a pipe:

```bash
printf 'Ada\n\t\n' | dotnet run --project examples/CustomTerminal
```

It types `Ada` into the name input, presses Tab to move the focus to the button, and presses Enter to click it. Each line of output is one screen.

## Built-in backends

| Backend | Where | What it does |
| --- | --- | --- |
| Console | `UseRazorConsole` | Writes ANSI to the console, drawing only the cells that changed. Owns the alternate screen buffer and mouse reporting, and watches the console for resizes. |
| Headless | `RazorConsole.Testing` | Records frames for `HeadlessTerminal` tests, and writes them as ANSI as well when `CaptureAnsiOutput` is set. |
| xterm.js | The website | Writes each frame as ANSI to an xterm.js terminal in the browser. |

To read frames without replacing the backend, for tooling or recording, `RazorConsole.Testing`'s `HeadlessTerminal` and `PtyTerminal` give you the same `TerminalFrame` type: `HeadlessTerminalFrame` and `PtyTerminalFrame` derive from it.
