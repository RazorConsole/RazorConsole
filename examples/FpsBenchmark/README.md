# FpsBenchmark

A real RazorConsole app (WidgetLayout pipeline) that re-renders as fast as possible and shows two live numbers: **Drawn FPS** (renderables Spectre actually writes to the terminal, counted by a delegating `IAnsiConsole`) and **Render FPS** (component updates completed by the pipeline, which can be higher because the live display coalesces redraws), plus average frame time, peak and average.

```powershell
dotnet run -c Release --project examples/FpsBenchmark -- --rows 20
```

- `--mode flat|tree|markdown|list|table|input` picks the scenario (default `flat`):
  - `flat` animates every row each frame.
  - `tree` renders `--panels N` (default 20) static panels, each a `Box` with `Rows` of `Columns` with long text, and only the header line of each panel changes, so the cost of measuring a deep tree shows up.
  - `markdown` is the complex render: a Markdown document (headings, lists, code blocks, a quote, tables) in a scrolling `Box`, scrolled one line every frame.
  - `list` renders `--items N` (default 1000) rows in a scrolling `Box`, scrolled one row every frame; it shows the cost of measuring a tall scroll content.
  - `table` renders a `SpectreTable` of `--rows N` rows (default 20) with a long-text column; only the title changes per frame.
  - `input` types `--keys N` (default 200) characters into a `TextInput` on a page of `--panels N` (default 5) static panels, in a headless terminal, and times each key until the frame that shows it. It reports the latency (p50, p95, max) instead of FPS, plus the bytes allocated per key. It runs by itself (no `--seconds`); `--runs N` repeats it.
- `--dirty N` limits the `tree` change to the first N panels (default: all of them), so the cost of a small change in a big tree shows up.
- `--text ascii|cjk|emoji` picks the text of the long cells (`tree`, `list`, `table`, and an extra paragraph in `markdown`). `cjk` and `emoji` take the slow, non-ASCII cell-width path.
- `--churn` makes the long text change every frame, so a text-measurement cache never hits (its worst case).
- `--rows N` sets the number of animated rows in `flat`, or the rows per panel in `tree` (default 20).
- `--size WxH` fixes the terminal size (for example `120x40`), so results are comparable between machines and terminal windows.
- `--seconds N --out file` runs headless: after N seconds the process writes a summary to the file and exits. Use it for before/after numbers. The summary has the render and drawn FPS, the frame time (p50 and p95, the milliseconds between two consecutive frames), the bytes allocated per frame and the GC collection counts per generation.
- `--format text|json|csv` picks the summary format (default `text`), for scripts and spreadsheets.
- `--runs N` (with `--seconds`) repeats the run in N fresh processes and reports the median, with the range of the drawn FPS. The FPS of a single run varies by several percent, so compare medians.
- Press Ctrl+C to exit.

Drawn FPS is the closest to what the user sees. Render FPS is a full `StateHasChanged` awaited through the renderer.

The scenarios live in `Components/BenchmarkScenarios.razor`, which the website project links too, so the live preview in the "How fast is the WidgetLayout renderer?" article renders the same `flat` markup (8 rows, 30-wide bars) and cannot drift from this example.
