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

## `compare-benchmarks.cs`: two git refs side by side

A single-file C# program (no project, .NET 10 or later), so it runs the same on Windows, Linux and macOS. It runs the
FpsBenchmark scenarios on two refs and prints a before/after table. Each ref is checked out into a temporary worktree
and measured with the current benchmark sources, so a ref that predates the benchmark can still be compared. Both refs
are built first and the build servers are stopped; then the runs alternate between the refs, so a change in the
machine's load affects both sides alike, and the median is compared.

```bash
dotnet run benchmarks/compare-benchmarks.cs -- --before main --after HEAD
dotnet run benchmarks/compare-benchmarks.cs -- --before main --after HEAD --seconds 10 --runs 5 --size 80x24 --scenarios tree,markdown
```

Close other heavy programs while it runs. FPS of `flat` is not reliable (the live display coalesces frames), so
read its frame time and allocations instead.
