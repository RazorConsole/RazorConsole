# Benchmarks

Two tools measure the widget layout pipeline. They look at it from different sides, so use both.

## `examples/FpsBenchmark`: the whole app, frame by frame

A real RazorConsole app that redraws as fast as it can. It reports FPS, the time between frames (p50 and p95), the bytes
allocated per frame and the GC counts, for the scenarios `flat`, `tree`, `markdown`, `list` and `table`, plus the key
latency of `input`. See [its README](../examples/FpsBenchmark/README.md) for the options.

## `RazorConsole.Layout.Benchmarks`: layout and paint without a terminal

BenchmarkDotNet micro-benchmarks that build the widget tree of a scenario and time the stages separately, with allocations:

| Benchmark | What it runs |
|---|---|
| `Translate` | virtual DOM to widget tree |
| `TranslateAndLayout` | translation, then measure and arrange |
| `TranslateLayoutAndPaint` | translation, layout, then paint |

A render batch builds a new widget tree, so every benchmark starts from a fresh translation. Subtract one row from the
next to get the layout cost and the paint cost. The scenarios are the same markup the FpsBenchmark app renders.

```powershell
dotnet run -c Release --project benchmarks/RazorConsole.Layout.Benchmarks -- --filter '*'
```

The benchmarks run in-process (`InProcessNoEmitToolchain`) because the repository's pinned SDKs and central package
versions are not shared with the project BenchmarkDotNet generates by default. Run them on an otherwise idle machine.

## `compare-benchmarks.ps1`: two git refs side by side

Runs the FpsBenchmark scenarios on two refs and prints a before/after table (median of several fresh-process runs).
Each ref is checked out into a temporary worktree and measured with the current benchmark sources, so a ref that
predates the benchmark can still be compared.

```powershell
./benchmarks/compare-benchmarks.ps1 -Before main -After HEAD
./benchmarks/compare-benchmarks.ps1 -Before main -After HEAD -Seconds 10 -Runs 5 -Scenario tree,markdown
```

Close other heavy programs while it runs, and compare numbers taken on the same machine in the same session.
