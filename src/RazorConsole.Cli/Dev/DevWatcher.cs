// Copyright (c) RazorConsole. All rights reserved.

using System.Xml;
using System.Xml.Linq;
using RazorConsole.Cli.Host;

namespace RazorConsole.Cli.Dev;

/// <summary>
/// Reports changes to the source files of a project and the projects it references, or to a single program file.
/// </summary>
/// <remarks>
/// Only files that a build reads are reported. An app often runs in its project's directory and writes files there; those
/// must not restart it.
/// </remarks>
internal sealed class DevWatcher : IDisposable
{
    // Editors write a file in several steps, and a save-all touches many files.
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(250);

    private static readonly HashSet<string> SourceExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".razor", ".resx", ".csproj", ".props", ".targets",
    };

    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", "artifacts", "node_modules",
    };

    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly Action<IReadOnlyList<string>> _changed;
    private readonly HashSet<string> _pending = new(StringComparer.Ordinal);
    private readonly ITimer _timer;

    private DevWatcher(Action<IReadOnlyList<string>> changed, TimeProvider time)
    {
        _changed = changed;
        _timer = time.CreateTimer(_ => Report(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// Watches a project file, or the project in a directory.
    /// </summary>
    public static DevWatcher ForProject(string project, Action<IReadOnlyList<string>> changed, TimeProvider time)
    {
        var watcher = new DevWatcher(changed, time);
        foreach (var directory in ProjectDirectories(project))
        {
            watcher.Watch(directory, "*", recursive: true, path => IsSource(directory, path));
        }

        return watcher;
    }

    /// <summary>
    /// Watches one file.
    /// </summary>
    public static DevWatcher ForFile(string file, Action<IReadOnlyList<string>> changed, TimeProvider time)
    {
        var watcher = new DevWatcher(changed, time);
        watcher.Watch(Path.GetDirectoryName(file)!, Path.GetFileName(file), recursive: false, static _ => true);
        return watcher;
    }

    public void Dispose()
    {
        foreach (var watcher in _watchers)
        {
            watcher.Dispose();
        }

        _timer.Dispose();
    }

    internal static bool IsSource(string root, string path)
    {
        var parts = Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar);
        if (parts[..^1].Any(static part => part.StartsWith('.') || IgnoredDirectories.Contains(part)))
        {
            return false;
        }

        var name = parts[^1];
        return !name.StartsWith('.')
            && (SourceExtensions.Contains(Path.GetExtension(name))
                || (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                    && (name.StartsWith("appsettings", StringComparison.OrdinalIgnoreCase) || name.Equals("launchSettings.json", StringComparison.OrdinalIgnoreCase))));
    }

    /// <summary>
    /// The directories of a project and of the projects it references, directly or not. A reference whose path uses
    /// MSBuild properties is left out.
    /// </summary>
    internal static IReadOnlyCollection<string> ProjectDirectories(string project)
    {
        var directories = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var files = new Queue<string>(Directory.Exists(project) ? Directory.EnumerateFiles(project, "*.*proj") : [project]);
        while (files.TryDequeue(out var file))
        {
            if (!seen.Add(file) || !File.Exists(file))
            {
                continue;
            }

            directories.Add(Path.GetDirectoryName(file)!);
            foreach (var reference in References(file))
            {
                files.Enqueue(Path.GetFullPath(reference.Replace('\\', Path.DirectorySeparatorChar), Path.GetDirectoryName(file)!));
            }
        }

        // A project with no readable file still has its own directory.
        directories.Add(ProjectFramework.ProjectDirectory(project));
        return directories;
    }

    private static IEnumerable<string> References(string file)
    {
        try
        {
            return XDocument.Load(file).Descendants()
                .Where(static element => element.Name.LocalName == "ProjectReference")
                .Select(static element => element.Attribute("Include")?.Value)
                .OfType<string>()
                .Where(static include => !include.Contains("$(", StringComparison.Ordinal))
                .ToList();
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private void Watch(string directory, string filter, bool recursive, Func<string, bool> matches)
    {
        var watcher = new FileSystemWatcher(directory, filter)
        {
            IncludeSubdirectories = recursive,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
        };
        void OnChange(string path)
        {
            if (matches(path))
            {
                Add(path);
            }
        }

        watcher.Changed += (_, e) => OnChange(e.FullPath);
        watcher.Created += (_, e) => OnChange(e.FullPath);
        watcher.Deleted += (_, e) => OnChange(e.FullPath);
        watcher.Renamed += (_, e) =>
        {
            OnChange(e.OldFullPath);
            OnChange(e.FullPath);
        };

        // Too many changes at once for the watcher's buffer: something changed, but not known what.
        watcher.Error += (_, _) => Add(directory);
        watcher.EnableRaisingEvents = true;
        _watchers.Add(watcher);
    }

    private void Add(string path)
    {
        lock (_pending)
        {
            _pending.Add(path);
        }

        _timer.Change(Settle, Timeout.InfiniteTimeSpan);
    }

    private void Report()
    {
        string[] paths;
        lock (_pending)
        {
            paths = [.. _pending];
            _pending.Clear();
        }

        if (paths.Length > 0)
        {
            _changed(paths);
        }
    }
}
