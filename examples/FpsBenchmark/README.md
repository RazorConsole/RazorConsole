# FpsBenchmark

A real RazorConsole app (WidgetLayout pipeline) that re-renders as fast as possible and shows two live numbers: **Drawn FPS** (renderables Spectre actually writes to the terminal, counted by a delegating `IAnsiConsole`) and **Render FPS** (component updates completed by the pipeline, which can be higher because the live display coalesces redraws), plus average frame time, peak and average.

```powershell
dotnet run -c Release --project examples/FpsBenchmark -- --rows 20
```

- `--mode flat|tree` picks the scenario (default `flat`). `flat` animates every row each frame. `tree` renders `--panels N` (default 20) static panels, each a `Box` with `Rows` of `Columns` with long text, and only the header line of each panel changes, so the cost of measuring a deep tree shows up.
- `--rows N` sets the number of animated rows in `flat`, or the rows per panel in `tree` (default 20).
- `--seconds N --out file` runs headless: after N seconds the process writes a one-line summary (render FPS, drawn FPS, frames, writes) to the file and exits. Use it for before/after numbers.
- Press Ctrl+C to exit.

Drawn FPS is the closest to what the user sees. Render FPS is a full `StateHasChanged` awaited through the renderer.
