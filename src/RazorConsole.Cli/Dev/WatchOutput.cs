// Copyright (c) RazorConsole. All rights reserved.

using System.Text.RegularExpressions;

namespace RazorConsole.Cli.Dev;

internal enum WatchEventKind
{
    /// <summary>Files changed; the text names them.</summary>
    Changed,

    /// <summary>The running app was updated; the text says how long it took.</summary>
    Applied,

    /// <summary>The change does not compile; the text has the errors.</summary>
    CompilationFailed,

    /// <summary>The first build, or one before a restart, succeeded; the app starts now.</summary>
    Built,

    /// <summary>The first build, or one before a restart, failed; the text has its output.</summary>
    BuildFailed,

    /// <summary>The app is built and started again, because the change cannot be applied to it.</summary>
    Restarting,

    /// <summary>The app ended by itself.</summary>
    AppExited,

    /// <summary>Something the app printed.</summary>
    AppOutput,

    /// <summary>Another problem <c>dotnet watch</c> reports.</summary>
    Problem,
}

internal sealed record WatchEvent(WatchEventKind Kind, string Text);

/// <summary>
/// Turns what <c>dotnet watch</c> prints into what happened.
/// </summary>
/// <remarks>
/// It has no output for programs, so this goes by its English messages. A message it does not know is ignored; the app
/// still updates.
/// </remarks>
internal sealed partial class WatchOutput(string projectDirectory)
{
    private const string Prefix = "dotnet watch ";

    private readonly List<string> _build = [];
    private readonly List<string> _errors = [];
    private string _partial = string.Empty;
    private bool _building = true;
    private bool _restarting;
    private bool _collecting;

    /// <summary>
    /// Reads the next piece of the output, which may end in the middle of a line.
    /// </summary>
    public IReadOnlyList<WatchEvent> Read(string output)
    {
        var lines = (_partial + output).Split('\n');
        _partial = lines[^1];
        var events = new List<WatchEvent>();
        foreach (var line in lines.AsSpan(0, lines.Length - 1))
        {
            Read(line.TrimEnd('\r'), events);
        }

        // The errors of one change arrive together.
        Flush(events);
        return events;
    }

    private void Read(string line, List<WatchEvent> events)
    {
        if (!line.StartsWith(Prefix, StringComparison.Ordinal))
        {
            Flush(events);
            ReadOther(line, events);
            return;
        }

        var message = line[Prefix.Length..];
        if (message.StartsWith('\u274C'))
        {
            _errors.Add(message[1..].Trim());
            return;
        }

        Flush(events);
        if (Files().Match(message) is { Success: true } files)
        {
            events.Add(new WatchEvent(WatchEventKind.Changed, files.Groups[1].Value));
        }
        else if (Applied().Match(message) is { Success: true } applied)
        {
            events.Add(new WatchEvent(WatchEventKind.Applied, applied.Groups[1].Value));
        }
        else if (message.Contains("due to compilation errors", StringComparison.Ordinal))
        {
            _collecting = true;
        }
        else if (message.Contains("Restart is needed", StringComparison.Ordinal))
        {
            _restarting = true;
            _building = true;
            events.Add(new WatchEvent(WatchEventKind.Restarting, string.Empty));
        }
        else if (message.Contains("] Exited", StringComparison.Ordinal))
        {
            // The one that is being replaced ends too.
            if (!_restarting)
            {
                events.Add(new WatchEvent(WatchEventKind.AppExited, message[(message.IndexOf("] Exited", StringComparison.Ordinal) + 2)..]));
            }

            _building = true;
        }
    }

    // The build's output, and between two builds the app's.
    private void ReadOther(string line, List<WatchEvent> events)
    {
        if (!_building && line.Contains("Determining projects to restore", StringComparison.Ordinal))
        {
            _building = true;
        }

        if (!_building)
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                events.Add(new WatchEvent(WatchEventKind.AppOutput, line));
            }

            return;
        }

        _build.Add(line);
        if (line.StartsWith("Time Elapsed", StringComparison.Ordinal))
        {
            if (_build.Any(static l => l.StartsWith("Build FAILED", StringComparison.Ordinal)))
            {
                events.Add(new WatchEvent(WatchEventKind.BuildFailed, DevBuild.Errors(string.Join('\n', _build), projectDirectory)));
            }
            else
            {
                _building = false;
                _restarting = false;
                events.Add(new WatchEvent(WatchEventKind.Built, string.Empty));
            }

            _build.Clear();
        }
    }

    private void Flush(List<WatchEvent> events)
    {
        if (_errors.Count == 0)
        {
            return;
        }

        var kind = _collecting ? WatchEventKind.CompilationFailed : WatchEventKind.Problem;
        events.Add(new WatchEvent(kind, DevBuild.Errors(string.Join('\n', _errors), projectDirectory)));
        _errors.Clear();
        _collecting = false;
    }

    [GeneratedRegex(@"Files? (?:updated|added|deleted|changed): (.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex Files();

    [GeneratedRegex(@"changes applied in (.+?)\.?$", RegexOptions.CultureInvariant)]
    private static partial Regex Applied();
}
