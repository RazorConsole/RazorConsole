#:property TargetFramework=net10.0
#:property TargetFrameworks=
#:property TreatWarningsAsErrors=false
#:property CodeAnalysisTreatWarningsAsErrors=false
#:property EnforceCodeStyleInBuild=false
#:property GenerateDocumentationFile=false
#:property PublishAot=false

// Runs the FpsBenchmark scenarios on two git refs and prints a before/after table.
//
// Usage: dotnet run benchmarks/compare-benchmarks.cs -- [--before main] [--after HEAD] [--seconds 8] [--runs 3]
//                                                      [--size 120x40] [--framework net10.0] [--scenarios flat,tree,markdown,list,table]
//
// Each ref is checked out into a temporary git worktree, so the working tree is never touched. The benchmark sources of
// the current working tree (examples/FpsBenchmark) are copied over the worktree's copy, so a ref that predates the
// benchmark can still be measured with the same scenarios.
//
// To keep the conditions equal, both refs are built first and the build servers are shut down, so nothing but the
// benchmark runs while it measures. Then every run alternates between the refs (before, after, before, after, ...), so a
// change in the machine's load hits both sides alike. The median of the runs is compared.
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

var before = Option("--before", "main");
var after = Option("--after", "HEAD");
var seconds = int.Parse(Option("--seconds", "8"), CultureInfo.InvariantCulture);
var runs = int.Parse(Option("--runs", "3"), CultureInfo.InvariantCulture);
var size = Option("--size", "120x40");
var framework = Option("--framework", "net10.0");
var scenarios = Option("--scenarios", "flat,tree,markdown,list,table").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

// The extra arguments of each scenario: the same ones the numbers in the pull request use.
var scenarioArgs = new Dictionary<string, string[]>
{
    ["flat"] = ["--mode", "flat", "--rows", "20"],
    ["tree"] = ["--mode", "tree", "--panels", "20", "--rows", "3"],
    ["markdown"] = ["--mode", "markdown"],
    ["list"] = ["--mode", "list", "--items", "1000"],
    ["table"] = ["--mode", "table", "--rows", "50"],
};

foreach (var name in scenarios)
{
    if (!scenarioArgs.ContainsKey(name))
    {
        Console.Error.WriteLine($"Unknown scenario '{name}'. Use: {string.Join(", ", scenarioArgs.Keys)}.");
        return 2;
    }
}

var repo = Capture("git", ["rev-parse", "--show-toplevel"], Directory.GetCurrentDirectory()).Trim();
var work = Path.Combine(Path.GetTempPath(), "razorconsole-bench-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(work);
var worktrees = new List<string>();

try
{
    var beforeProject = BuildRef(before, "before");
    var afterProject = BuildRef(after, "after");

    // Stop the compiler and build servers, so they do not use the CPU while the benchmarks measure.
    Run("dotnet", ["build-server", "shutdown"], repo, quiet: true);

    var output = Path.Combine(work, "run.json");
    var samples = new Dictionary<string, (List<JsonElement> Before, List<JsonElement> After)>();
    foreach (var name in scenarios)
    {
        var benchArgs = scenarioArgs[name].Concat(["--size", size, "--seconds", seconds.ToString(CultureInfo.InvariantCulture), "--format", "json", "--out", output]).ToArray();

        // A discarded run per side warms the disk cache and the runtime before anything is recorded.
        Console.WriteLine($"  {name} warm-up...");
        Measure(beforeProject, benchArgs, output);
        Measure(afterProject, benchArgs, output);

        var beforeRuns = new List<JsonElement>();
        var afterRuns = new List<JsonElement>();
        for (var run = 1; run <= runs; run++)
        {
            Console.WriteLine($"  {name} run {run}/{runs} (before, then after)...");
            beforeRuns.Add(Measure(beforeProject, benchArgs, output));
            afterRuns.Add(Measure(afterProject, benchArgs, output));
        }

        samples[name] = (beforeRuns, afterRuns);
    }

    PrintTable(samples);
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
finally
{
    foreach (var tree in worktrees)
    {
        Run("git", ["worktree", "remove", "--force", tree], repo, quiet: true);
    }

    Run("git", ["worktree", "prune"], repo, quiet: true);
    try
    {
        Directory.Delete(work, recursive: true);
    }
    catch (IOException)
    {
    }
}

// Checks the ref out into a worktree and builds the benchmark there. Returns the project path.
string BuildRef(string gitRef, string label)
{
    var tree = Path.Combine(work, label);
    Require(Run("git", ["worktree", "add", "--detach", tree, gitRef], repo, quiet: true), $"Cannot check out {gitRef}.");
    worktrees.Add(tree);

    // Run the current benchmark sources against the ref's library code.
    CopyDirectory(Path.Combine(repo, "examples", "FpsBenchmark"), Path.Combine(tree, "examples", "FpsBenchmark"));
    foreach (var file in new[] { "mise.toml", "global.json" })
    {
        var source = Path.Combine(repo, file);
        var target = Path.Combine(tree, file);
        if (File.Exists(source) && !File.Exists(target))
        {
            File.Copy(source, target);
        }
    }

    var project = Path.Combine(tree, "examples", "FpsBenchmark", "FpsBenchmark.csproj");
    Console.WriteLine($"Building {label} ({gitRef})...");
    Require(Run("dotnet", ["build", project, "-c", "Release", "-f", framework, "--nologo", "-v", "quiet"], repo, quiet: true), $"The build of {gitRef} failed.");
    return project;
}

// One headless run in a fresh process; returns the parsed JSON result.
JsonElement Measure(string project, string[] benchArgs, string outFile)
{
    File.Delete(outFile);
    Run("dotnet", ["run", "-c", "Release", "--no-build", "-f", framework, "--project", project, "--", .. benchArgs], repo, quiet: true);
    if (!File.Exists(outFile))
    {
        throw new InvalidOperationException($"The run produced no result: {string.Join(' ', benchArgs)}");
    }

    using var document = JsonDocument.Parse(File.ReadAllText(outFile));
    return document.RootElement.Clone();
}

void PrintTable(Dictionary<string, (List<JsonElement> Before, List<JsonElement> After)> results)
{
    string[] header = ["Scenario", "FPS before", "FPS after", "FPS change", "FPS spread b/a", "p95 ms before", "p95 ms after", "KB/frame before", "KB/frame after"];
    var rows = new List<string[]> { header };
    foreach (var name in scenarios)
    {
        var (b, a) = results[name];
        var beforeFps = Values(b, "drawnFps");
        var afterFps = Values(a, "drawnFps");
        var beforeMedian = Median(beforeFps);
        var afterMedian = Median(afterFps);
        rows.Add(
        [
            name,
            F(beforeMedian, 1),
            F(afterMedian, 1),
            $"{(afterMedian / beforeMedian - 1) * 100:+0.0;-0.0}%".Replace(',', '.'),
            $"{F(beforeFps.Min(), 0)}-{F(beforeFps.Max(), 0)} / {F(afterFps.Min(), 0)}-{F(afterFps.Max(), 0)}",
            F(Median(Values(b, "frameMsP95")), 2),
            F(Median(Values(a, "frameMsP95")), 2),
            F(Median(Values(b, "allocatedBytesPerFrame")) / 1024, 0),
            F(Median(Values(a, "allocatedBytesPerFrame")) / 1024, 0),
        ]);
    }

    var widths = Enumerable.Range(0, header.Length).Select(i => rows.Max(r => r[i].Length)).ToArray();
    Console.WriteLine();
    Console.WriteLine($"Before: {before}   After: {after}   ({seconds} s x {runs} runs interleaved, median, {size}, {framework})");
    foreach (var row in rows)
    {
        Console.WriteLine(string.Join("  ", row.Select((cell, i) => cell.PadLeft(widths[i]))));
    }
}

static double[] Values(List<JsonElement> runs, string property)
    => runs.Select(r => r.GetProperty(property).GetDouble()).ToArray();

static double Median(double[] values)
{
    var sorted = values.Order().ToArray();
    var middle = sorted.Length / 2;
    return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
}

static string F(double value, int digits) => value.ToString("F" + digits, CultureInfo.InvariantCulture);

string Option(string name, string fallback)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : fallback;
}

static void Require(int exitCode, string message)
{
    if (exitCode != 0)
    {
        throw new InvalidOperationException(message);
    }
}

static void CopyDirectory(string source, string target)
{
    foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
    {
        // bin and obj of the working tree must not leak into the worktree.
        var relative = Path.GetRelativePath(source, directory);
        if (relative.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
        {
            continue;
        }

        Directory.CreateDirectory(Path.Combine(target, relative));
    }

    foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
    {
        var relative = Path.GetRelativePath(source, file);
        if (relative.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
        {
            continue;
        }

        var destination = Path.Combine(target, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(file, destination, overwrite: true);
    }
}

static int Run(string fileName, string[] arguments, string workingDirectory, bool quiet)
{
    using var process = Start(fileName, arguments, workingDirectory);
    process.OutputDataReceived += (_, e) => { if (!quiet && e.Data is not null) { Console.WriteLine(e.Data); } };
    process.ErrorDataReceived += (_, _) => { };
    process.BeginOutputReadLine();
    process.BeginErrorReadLine();
    process.WaitForExit();
    return process.ExitCode;
}

static string Capture(string fileName, string[] arguments, string workingDirectory)
{
    using var process = Start(fileName, arguments, workingDirectory);
    var text = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    return text;
}

static Process Start(string fileName, string[] arguments, string workingDirectory)
{
    var startInfo = new ProcessStartInfo(fileName)
    {
        WorkingDirectory = workingDirectory,
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        RedirectStandardInput = true,
    };

    foreach (var argument in arguments)
    {
        startInfo.ArgumentList.Add(argument);
    }

    var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"Cannot start {fileName}.");
    process.StandardInput.Close();
    return process;
}
