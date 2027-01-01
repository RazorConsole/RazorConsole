// Copyright (c) RazorConsole. All rights reserved.

using System.CommandLine;
using System.CommandLine.Parsing;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using RazorConsole.Cli.Dev;
using RazorConsole.Cli.Operations;
using RazorConsole.Core.Diagnostics.Protocol;
using RazorConsole.Core.Input;

namespace RazorConsole.Cli.Commands;

internal sealed partial class CliCommandLine
{
    private const int MaxTerminalSize = 1000;

    /// <summary>
    /// Builds every verb and returns the ones that take the arguments after <c>--</c>.
    /// </summary>
    private IReadOnlyList<Command> AddVerbs()
    {
        var dev = AddDevVerb();
        var start = AddSessionVerbs();
        AddInputVerbs();
        AddScreenVerbs();
        AddWaitVerbs();
        AddAppVerbs();
        AddToolVerbs();
        return [dev, start];
    }

    private Command AddDevVerb()
    {
        var target = new TargetOptions(defaultsToProject: true);
        var width = OptionalIntOption("--width", 1, "The app's terminal width in columns. Defaults to this terminal's.", MaxTerminalSize);
        var height = OptionalIntOption("--height", 1, "The app's terminal height in rows. Defaults to this terminal's.", MaxTerminalSize);
        var noWatch = new Option<bool>("--no-watch") { Description = "Do not update the app when files change." };
        var open = new Option<bool>("--open") { Description = "Open the dev UI in the browser." };
        var keep = new Option<bool>("--keep") { Description = "Leave the app running in its session after quitting." };
        var escape = new Option<EscapeKey?>("--escape-key")
        {
            Description = "The key that returns from the app's screen (v) to the dev console, such as Ctrl+T. Defaults to Ctrl+].",
            HelpName = "key",
            CustomParser = static result =>
            {
                if (EscapeKey.TryParse(result.Tokens[0].Value, out var key))
                {
                    return key;
                }

                result.AddError($"'{result.Tokens[0].Value}' cannot be the escape key. Use Ctrl with a letter other than H, I, J and M, or with \\, ], ^ or _.");
                return null;
            },
        };
        var noUi = NoUiOption();
        var dev = new Command("dev", "Develop an app: build and run it, update it while it runs when files change, and show what happens. Pass the app's arguments after --.")
        {
            width, height, noWatch, noUi, open, keep, escape,
        };
        target.AddTo(dev);
        Add(_root, dev, context =>
        {
            if (context.Get(open) && context.Get(noUi))
            {
                throw new CliUsageException("Use only one of --open and --no-ui.");
            }

            var (kind, path) = target.Read(context) ?? (StartTargetKind.Project, ".");
            path = FullPath(path);
            if (kind == StartTargetKind.Project && (Directory.Exists(path) ? !Directory.EnumerateFiles(path, "*.*proj").Any() : !File.Exists(path)))
            {
                throw new CliUsageException($"There is no project in '{path}'. Pass --project, --dll or --exe.");
            }

            return new DevRequest(
                kind,
                path,
                context.AppArguments,
                target.ReadEnvironment(context),
                context.Get(target.WorkingDirectory) is { } directory ? FullPath(directory) : null,
                context.Get(target.Framework),
                context.Get(target.Configuration),
                context.Get(width),
                context.Get(height),
                context.Get(noWatch),
                context.Get(noUi),
                context.Get(open),
                context.Get(keep),
                context.Get(escape));
        });
        return dev;
    }

    /// <summary>
    /// What to run and how to build it: the options <c>start</c> and <c>dev</c> share.
    /// </summary>
    private sealed class TargetOptions(bool defaultsToProject)
    {
        private readonly Option<string?> _exe = new("--exe") { Description = "Start an executable.", HelpName = "path" };
        private readonly Option<string?> _dll = new("--dll") { Description = "Start an assembly with dotnet.", HelpName = "path" };
        private readonly Option<string?> _project = new("--project")
        {
            Description = defaultsToProject ? "Build and start a project. Defaults to the one in the current directory." : "Build and start a project.",
            HelpName = "dir",
        };
        private readonly Option<List<KeyValuePair<string, string>>> _environment = new("--env")
        {
            Description = "Set an environment variable for the app. Repeat for more.",
            HelpName = "NAME=value",
            Arity = ArgumentArity.ZeroOrMore,
            CustomParser = ParseEnvironment,
        };

        public Option<string?> Framework { get; } = new("--framework")
        {
            Description = "With --project, the target framework to build and run, such as net9.0. Defaults to the highest one with an installed runtime.",
            HelpName = "tfm",
        };

        public Option<string?> Configuration { get; } = new("--configuration")
        {
            Description = "With --project, the build configuration to build and run, such as Release. Defaults to Debug.",
            HelpName = "name",
        };

        public Option<string?> WorkingDirectory { get; } = new("--cwd") { Description = "The app's working directory.", HelpName = "dir" };

        public void AddTo(Command command)
        {
            foreach (Option option in new Option[] { _exe, _dll, _project, Framework, Configuration, _environment, WorkingDirectory })
            {
                command.Add(option);
            }
        }

        /// <summary>
        /// The target, or <see langword="null"/> when none is given and there is a default.
        /// </summary>
        public (StartTargetKind Kind, string Path)? Read(VerbContext context)
        {
            var targets = new (StartTargetKind Kind, string? Path)[]
            {
                (StartTargetKind.Exe, context.Get(_exe)),
                (StartTargetKind.Dll, context.Get(_dll)),
                (StartTargetKind.Project, context.Get(_project)),
            }.Where(static target => target.Path is not null).ToList();
            if (targets.Count > 1 || (targets.Count == 0 && !defaultsToProject))
            {
                throw new CliUsageException(defaultsToProject ? "Use only one of --exe, --dll or --project." : "Use exactly one of --exe, --dll or --project.");
            }

            var isProject = targets.Count == 0 || targets[0].Kind == StartTargetKind.Project;
            CheckProjectOption("--framework", context.Get(Framework), "a target framework, such as net9.0", isProject);
            CheckProjectOption("--configuration", context.Get(Configuration), "a build configuration, such as Release", isProject);
            return targets.Count == 0 ? null : (targets[0].Kind, targets[0].Path!);
        }

        public IReadOnlyDictionary<string, string> ReadEnvironment(VerbContext context)
        {
            var variables = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (name, value) in context.Get(_environment) ?? [])
            {
                variables[name] = value;
            }

            return variables;
        }

        private static void CheckProjectOption(string name, string? value, string expected, bool isProject)
        {
            if (value is null)
            {
                return;
            }

            if (!isProject)
            {
                throw new CliUsageException($"{name} can only be used with --project.");
            }

            if (string.IsNullOrWhiteSpace(value))
            {
                throw new CliUsageException($"{name} needs {expected}.");
            }
        }
    }

    private Command AddSessionVerbs()
    {
        var startName = SessionNameArgument("The session name. Defaults to s1, s2, …");
        var target = new TargetOptions(defaultsToProject: false);
        var width = IntOption("--width", StartRequest.DefaultWidth, 1, MaxTerminalSize, "The terminal width in columns.");
        var height = IntOption("--height", StartRequest.DefaultHeight, 1, MaxTerminalSize, "The terminal height in rows.");
        var term = new Option<string>("--term")
        {
            Description = "The TERM value on Linux and macOS.",
            DefaultValueFactory = _ => StartRequest.DefaultTerminalType,
        };
        var noWait = new Option<bool>("--no-wait") { Description = "Return without waiting for the first frame." };
        var noUi = NoUiOption();
        var start = new Command("start", "Start an app in a new PTY session. Pass the app's arguments after --.")
        {
            startName, width, height, term, noWait, noUi,
        };
        target.AddTo(start);
        Add(_root, start, context =>
        {
            var (kind, path) = target.Read(context)!.Value;
            return new StartRequest(
                context.Get(startName),
                kind,
                FullPath(path),
                context.AppArguments,
                context.Get(width),
                context.Get(height),
                target.ReadEnvironment(context),
                context.Get(target.WorkingDirectory) is { } directory ? FullPath(directory) : null,
                context.Get(term)!,
                context.Get(noWait),
                context.Get(target.Framework),
                context.Get(target.Configuration),
                context.Get(noUi));
        });

        var stopName = SessionNameArgument("The session to stop. Defaults to the current session.");
        Add(_root, new Command("stop", "Stop a session: Ctrl+C first, then kill after --timeout (default 5s).") { stopName }, context =>
            new StopRequest(context.Get(stopName), context.Get(_timeout) ?? StopRequest.DefaultTimeout));

        var restartName = SessionNameArgument("The session to restart. Defaults to the current session.");
        Add(_root, new Command("restart", "Stop a session and start it again with the same options.") { restartName }, context =>
            new RestartRequest(context.Get(restartName)));

        var columns = IntArgument("cols", 1, MaxTerminalSize, "The new width in columns.");
        var rows = IntArgument("rows", 1, MaxTerminalSize, "The new height in rows.");
        Add(_root, new Command("resize", "Resize the session's terminal.") { columns, rows }, context =>
            new ResizeRequest(context.Get(columns), context.Get(rows)));

        Add(_root, new Command("list", "List the sessions."), static _ => new ListRequest());

        var useName = new Argument<string>("name") { Description = "The session to make current." };
        useName.Validators.Add(static result => ValidateSessionName(result, result.GetValueOrDefault<string>()));
        Add(_root, new Command("use", "Make a session the current one.") { useName }, context =>
            new UseRequest(context.Get(useName)!));

        Add(_root, new Command("apps", "List the running apps with diagnostics enabled, to attach to."), static _ => new AppsRequest());

        var processId = IntArgument("pid", 1, int.MaxValue, "The process ID of a running app with diagnostics enabled.");
        var attachName = SessionNameArgument("The session name. Defaults to a1, a2, …");
        var attachNoUi = NoUiOption();
        Add(_root, new Command("attach", "Attach to a running app through its diagnostics endpoint (see apps). Its screen is shown in the dev UI.") { processId, attachName, attachNoUi }, context =>
            new AttachRequest(context.Get(processId), context.Get(attachName), context.Get(attachNoUi)));

        var detachName = SessionNameArgument("The attached session to drop. Defaults to the current session.");
        Add(_root, new Command("detach", "Drop an attached session. The app keeps running.") { detachName }, context =>
            new DetachRequest(context.Get(detachName)));

        return start;
    }

    private static Option<bool> NoUiOption()
        => new("--no-ui") { Description = "Do not start the dev UI, the browser page that shows the sessions." };

    private void AddInputVerbs()
    {
        var keys = new Argument<List<ConsoleKeyInfo>>("key")
        {
            Description = "Keys such as Tab, Enter, Ctrl+C, Shift+Tab, F5 or a.",
            Arity = ArgumentArity.OneOrMore,
            CustomParser = ParseKeys,
        };
        var keysElement = ElementOption("Focus this element first (through the app, like focus --set), then press the keys.");
        Add(_root, new Command("keys", "Press keys. They are real input: the app handles them, so Tab may do more than move focus.") { keys, keysElement }, context =>
            new KeysRequest(context.Get(keys)!, context.Get(keysElement)));

        var typeText = new Argument<string>("text") { Description = "The text to type." };
        Add(_root, new Command("type", "Type text, one key per character.") { typeText }, context =>
            new TypeRequest(context.Get(typeText)!));

        var pasteText = new Argument<string>("text") { Description = "The text to paste." };
        Add(_root, new Command("paste", "Paste text, bracketed when the app enabled bracketed paste.") { pasteText }, context =>
            new PasteRequest(context.Get(pasteText)!));

        var rawData = new Argument<string>("escaped")
        {
            Description = @"Terminal input with escapes: \e, \xHH, \uHHHH, \r, \n, \t, \0, \\.",
            CustomParser = ParseEscapes,
        };
        Add(_root, new Command("raw", "Write raw terminal input.") { rawData }, context =>
            new RawRequest(context.Get(rawData)!));

        var clickX = CoordinateArgument("x", ArgumentArity.ZeroOrOne);
        var clickY = CoordinateArgument("y", ArgumentArity.ZeroOrOne);
        var clickText = new Option<string?>("--text") { Description = "Click this text on the screen." };
        var nth = IntOption("--nth", 1, 1, int.MaxValue, "Which occurrence of --text to click.");
        var clickElement = ElementOption("Click this element.");
        var clickButton = ButtonOption();
        var doubleClick = new Option<bool>("--double") { Description = "Click twice." };
        var click = new Command("click", "Click a cell (<x> <y>), text on the screen (--text) or an element (--element).")
        {
            clickX, clickY, clickText, nth, clickElement, clickButton, doubleClick,
        };
        Add(_root, click, context =>
        {
            var x = context.Get(clickX);
            var y = context.Get(clickY);
            if (x.HasValue != y.HasValue)
            {
                throw new CliUsageException("Give both <x> and <y>.");
            }

            var text = context.Get(clickText);
            var element = context.Get(clickElement);
            var targets = (x.HasValue ? 1 : 0) + (text is null ? 0 : 1) + (element is null ? 0 : 1);
            if (targets != 1)
            {
                throw new CliUsageException("Click exactly one target: <x> <y>, --text or --element.");
            }

            if (context.IsGiven(nth) && text is null)
            {
                throw new CliUsageException("--nth needs --text.");
            }

            return new ClickRequest(x, y, text, context.Get(nth), element, context.Get(clickButton) ?? 0, context.Get(doubleClick));
        });

        var mouseKind = new Argument<string>("action") { Description = "What the mouse does." };
        mouseKind.AcceptOnlyFromAmong("move", "down", "up", "wheel");
        var mouseX = CoordinateArgument("x", ArgumentArity.ExactlyOne);
        var mouseY = CoordinateArgument("y", ArgumentArity.ExactlyOne);
        var mouseButton = ButtonOption();
        var delta = new Option<int>("--delta")
        {
            Description = "For wheel, the rows to scroll: positive down, negative up.",
            DefaultValueFactory = _ => 3,
            CustomParser = static result =>
            {
                var value = ParseNumber(result, "--delta", int.MinValue, int.MaxValue);
                if (value == 0)
                {
                    result.AddError("--delta must not be 0.");
                }

                return (int?)value ?? 3;
            },
        };
        Add(_root, new Command("mouse", "Send one mouse event.") { mouseKind, mouseX, mouseY, mouseButton, delta }, context =>
        {
            var kind = context.Get(mouseKind) switch
            {
                "move" => TerminalMouseKind.Move,
                "down" => TerminalMouseKind.Down,
                "up" => TerminalMouseKind.Up,
                _ => TerminalMouseKind.Wheel,
            };
            if (context.IsGiven(delta) && kind != TerminalMouseKind.Wheel)
            {
                throw new CliUsageException("--delta only applies to wheel.");
            }

            return new MouseRequest(kind, context.Get(mouseX)!.Value, context.Get(mouseY)!.Value, context.Get(mouseButton) ?? 0, context.Get(delta));
        });
    }

    private void AddScreenVerbs()
    {
        var format = new Option<string>("--format")
        {
            Description = "text, ansi (with colors), json (with cells), svg or png (images).",
            DefaultValueFactory = _ => "text",
        };
        format.AcceptOnlyFromAmong("text", "ansi", "json", "svg", "png");
        var output = new Option<string?>("--output", "-o")
        {
            Description = "With --format svg or png: write the image to this file instead of printing it. A PNG needs it.",
            HelpName = "file",
        };
        var region = new Option<DiagnosticsRegion?>("--region")
        {
            Description = "Only this part of the screen.",
            HelpName = "x,y,w,h",
            CustomParser = ParseRegion,
        };
        Add(_root, new Command("screen", "Show the screen.") { format, region, output }, context =>
        {
            var screenFormat = context.Get(format) switch
            {
                "ansi" => ScreenFormat.Ansi,
                "json" => ScreenFormat.Json,
                "svg" => ScreenFormat.Svg,
                "png" => ScreenFormat.Png,
                _ => ScreenFormat.Text,
            };
            var path = context.Get(output);
            if (path is not null && screenFormat is not (ScreenFormat.Svg or ScreenFormat.Png))
            {
                throw new CliUsageException("--output needs --format svg or png.");
            }

            if (path is null && screenFormat == ScreenFormat.Png)
            {
                throw new CliUsageException("--format png needs --output <file>.");
            }

            return new ScreenRequest(screenFormat, context.Get(region), path);
        });

        AddRecordVerbs();

        var last = IntOption("--last", 1, 1, FramesRequest.MaxFrames, "How many recent frames to show.");
        Add(_root, new Command("frames", "Show recent frames of a PTY session.") { last }, context =>
            new FramesRequest(context.Get(last)));

        var from = OptionalLongOption("--from", "The older frame. Defaults to the one before --to.", "frame");
        var to = OptionalLongOption("--to", "The newer frame. Defaults to the latest.", "frame");
        Add(_root, new Command("diff", "Show the lines that changed between two frames.") { from, to }, context =>
            new DiffRequest(context.Get(from), context.Get(to)));

        var since = OptionalLongOption("--since", "Start at this offset from an earlier call's next.", "offset");
        var maxBytes = OptionalIntOption("--max-bytes", 1, "Return at most this much output.");
        Add(_root, new Command("output", "Show the raw output of a PTY session.") { since, maxBytes }, context =>
            new OutputRequest(context.Get(since), context.Get(maxBytes)));
    }

    private void AddWaitVerbs()
    {
        var wait = new WaitOptions();
        var waitCommand = new Command("wait", "Wait until a condition holds, up to --timeout.");
        wait.AddTo(waitCommand);
        Add(_root, waitCommand, context => new WaitRequest(wait.Build(context)));

        var assert = new WaitOptions();
        var not = new Option<bool>("--not") { Description = "Pass when the condition does not hold." };
        var assertCommand = new Command("assert", "Check a condition now; exit 1 when it fails.") { not };
        assert.AddTo(assertCommand);
        Add(_root, assertCommand, context => new AssertRequest(assert.Build(context), context.Get(not)));
    }

    private void AddAppVerbs()
    {
        var treeSelector = new Argument<string?>("selector") { Description = "Show only this subtree.", Arity = ArgumentArity.ZeroOrOne };
        var depth = OptionalIntOption("--depth", 0, "How many levels to show.");
        var noText = new Option<bool>("--no-text") { Description = "Leave out text content." };
        var noLayout = new Option<bool>("--no-layout") { Description = "Leave out layout." };
        Add(_root, new Command("tree", "Show the component tree.") { treeSelector, depth, noText, noLayout }, context =>
            new TreeRequest(context.Get(treeSelector), context.Get(depth), !context.Get(noText), !context.Get(noLayout)));

        var findSelector = new Argument<string>("selector") { Description = "What to find." };
        var first = new Option<bool>("--first") { Description = "Return only the first match." };
        var all = new Option<bool>("--all") { Description = "Return every match (the default)." };
        Add(_root, new Command("find", "Find elements.") { findSelector, first, all }, context =>
        {
            RequireAtMostOne(("--first", context.Get(first)), ("--all", context.Get(all)));
            return new FindRequest(context.Get(findSelector)!, context.Get(first));
        });

        var visibleOnly = new Option<bool>("--visible") { Description = "Leave out the elements that are not on screen." };
        Add(_root, new Command("elements", "List the elements a user can act on, each with a selector for it.") { visibleOnly }, context =>
            new ElementsRequest(context.Get(visibleOnly)));

        var inspectSelector = new Argument<string>("selector") { Description = "The element to inspect." };
        Add(_root, new Command("inspect", "Show one element in detail.") { inspectSelector }, context =>
            new InspectRequest(context.Get(inspectSelector)!));

        var inspectX = CoordinateArgument("x", ArgumentArity.ExactlyOne);
        var inspectY = CoordinateArgument("y", ArgumentArity.ExactlyOne);
        Add(_root, new Command("inspect-at", "Show the element and the cell at a screen position.") { inspectX, inspectY }, context =>
            new InspectAtRequest(context.Get(inspectX)!.Value, context.Get(inspectY)!.Value));

        var list = new Option<bool>("--list") { Description = "List the focusable elements (the default)." };
        var set = new Option<string?>("--set") { Description = "Focus the element with this key.", HelpName = "key" };
        var next = new Option<bool>("--next") { Description = "Move focus forward." };
        var previous = new Option<bool>("--prev") { Description = "Move focus back." };
        Add(_root, new Command("focus", "Show or move focus. --set, --next and --prev change the app's focus state directly and fire focus events only; to press the key, use 'keys Tab'.") { list, set, next, previous }, context =>
        {
            var key = context.Get(set);
            RequireAtMostOne(("--list", context.Get(list)), ("--set", key is not null), ("--next", context.Get(next)), ("--prev", context.Get(previous)));
            var action = key is not null ? FocusAction.Set
                : context.Get(next) ? FocusAction.Next
                : context.Get(previous) ? FocusAction.Previous
                : FocusAction.List;
            return new FocusRequest(action, key);
        });

        var go = new Option<string?>("--go") { Description = "Navigate to this route.", HelpName = "uri" };
        Add(_root, new Command("route", "Show the current route, or navigate.") { go }, context =>
            new RouteRequest(context.Get(go)));

        var errorsSince = OptionalLongOption("--since", "Only entries after this sequence number.", "seq");
        var errorsFollow = new Option<bool>("--follow") { Description = "Keep streaming new entries as NDJSON until Ctrl+C or --timeout." };
        Add(_root, new Command("errors", "Show errors the app caught.") { errorsSince, errorsFollow }, context =>
            new ErrorsRequest(context.Get(errorsSince), context.Get(errorsFollow)));

        var eventsSince = OptionalLongOption("--since", "Only entries after this sequence number.", "seq");
        var eventsFollow = new Option<bool>("--follow") { Description = "Keep streaming new entries as NDJSON until Ctrl+C or --timeout." };
        Add(_root, new Command("events", "Show the input the app received: keys, text and mouse, and where it came from.") { eventsSince, eventsFollow }, context =>
            new EventsRequest(context.Get(eventsSince), context.Get(eventsFollow)));

        var logsSince = OptionalLongOption("--since", "Only entries after this sequence number.", "seq");
        var level = new Option<string?>("--level") { Description = "The minimum level: Trace, Debug, Information, Warning, Error or Critical." };
        level.Validators.Add(static result =>
        {
            if (result.GetValueOrDefault<string?>() is { } value && !TryParseLogLevel(value, out _))
            {
                result.AddError($"'{value}' is not a log level. Use Trace, Debug, Information, Warning, Error or Critical.");
            }
        });
        var category = new Option<string?>("--category") { Description = "Only categories that start with this." };
        var logsFollow = new Option<bool>("--follow") { Description = "Keep streaming new entries as NDJSON until Ctrl+C or --timeout." };
        Add(_root, new Command("logs", "Show the app's log entries.") { logsSince, level, category, logsFollow }, context =>
        {
            var name = context.Get(level) is { } value && TryParseLogLevel(value, out var parsed) ? parsed.ToString() : null;
            return new LogsRequest(context.Get(logsSince), name, context.Get(category), context.Get(logsFollow));
        });

        Add(_root, new Command("stats", "Show render statistics."), static _ => new StatsRequest());
    }

    private void AddToolVerbs()
    {
        var fix = new Option<bool>("--fix") { Description = "Remove stale state files that the checks find." };
        Add(_root, new Command("doctor", "Check the environment, the session host and a real terminal session. Starts the session host if none runs, and stops it again afterwards.") { fix }, context =>
            new DoctorRequest(context.Get(fix)));

        var host = new Command("host", "Manage the background session host.");
        _root.Add(host);
        Add(host, new Command("status", "Show whether the host runs, its version and its sessions."), static _ => new HostStatusRequest());
        Add(host, new Command("stop", "Stop the host and every session in it."), static _ => new HostStopRequest());

        Add(_root, new Command("mcp", "Serve these commands to an AI agent as an MCP server over stdio. -s and --timeout set the defaults of its tools."), static _ => new McpRequest());

        var idleTimeout = OptionalDurationOption("--idle-timeout", "Exit after this long with no sessions and no clients (at least 10s before the first client connects). Defaults to 10m.");
        var hostRun = new Command("__host", "Run the session host in this process.") { idleTimeout };
        hostRun.Hidden = true;
        Add(_root, hostRun, context => new HostRunRequest(context.Get(idleTimeout) ?? HostRunRequest.DefaultIdleTimeout));
    }

    private void AddRecordVerbs()
    {
        static Option<string?> OutputOption() => new("--output", "-o")
        {
            Description = "The file to write. Defaults to the host's recordings directory.",
            HelpName = "file",
        };

        static Option<string?> FormatOption(string description, params string[] formats)
        {
            var option = new Option<string?>("--format") { Description = description, HelpName = string.Join('|', formats) };
            option.AcceptOnlyFromAmong(formats);
            return option;
        }

        var record = new Command("record", "Record the terminal as an asciinema file (asciicast v3), a GIF or an MP4.");
        _root.Add(record);
        Add(record, new Command("start", "Start recording from the screen as it is now."), static _ => new RecordRequest(RecordAction.Start));

        var stopOutput = OutputOption();
        var stopFormat = FormatOption("cast (the default), gif or mp4 (needs ffmpeg). Also taken from the extension of --output.", "cast", "gif", "mp4");
        var stopRender = new RenderCliOptions();
        var stop = new Command("stop", "Stop recording and write the file.") { stopOutput, stopFormat };
        stopRender.AddTo(stop);
        Add(record, stop, context =>
        {
            var path = context.Get(stopOutput) is { } value ? FullPath(value) : null;
            var format = Format(context.Get(stopFormat), path, RecordFormat.Cast);
            return new RecordRequest(RecordAction.Stop, null, path, format, stopRender.Build(context, format, FullPath));
        });

        var saveOutput = OutputOption();
        var saveLast = OptionalDurationOption("--last", "How far back the recording starts, such as 30s or 2m, at most 10m. Defaults to 30s. It can start up to 2s earlier.");
        var saveFormat = FormatOption("cast (the default), gif or mp4 (needs ffmpeg). Also taken from the extension of --output.", "cast", "gif", "mp4");
        var saveRender = new RenderCliOptions();
        var save = new Command("save", "Write the last stretch of the session as a recording, without having started one.") { saveLast, saveOutput, saveFormat };
        saveRender.AddTo(save);
        Add(record, save, context =>
        {
            var last = context.Get(saveLast);
            if (last is { } value && (value <= TimeSpan.Zero || value > TimeSpan.FromMinutes(10)))
            {
                throw new CliUsageException("--last must be greater than 0 and at most 10m.");
            }

            var path = context.Get(saveOutput) is { } file ? FullPath(file) : null;
            var format = Format(context.Get(saveFormat), path, RecordFormat.Cast);
            return new RecordRequest(RecordAction.Save, last, path, format, saveRender.Build(context, format, FullPath));
        });

        var renderInput = new Argument<string>("cast") { Description = "An asciicast file (version 2 or 3)." };
        var renderOutput = new Option<string?>("--output", "-o")
        {
            Description = "The file to write. Defaults to the input with the extension of the format.",
            HelpName = "file",
        };
        var renderFormat = FormatOption("gif (the default) or mp4 (needs ffmpeg). Also taken from the extension of --output.", "gif", "mp4");
        var renderOptions = new RenderCliOptions();
        var render = new Command("render", "Draw an asciicast file as a GIF or MP4. Needs no session.") { renderInput, renderOutput, renderFormat };
        renderOptions.AddTo(render);
        Add(record, render, context =>
        {
            var input = FullPath(context.Get(renderInput)!);
            var path = context.Get(renderOutput) is { } value ? FullPath(value) : null;
            var format = Format(context.Get(renderFormat), path, RecordFormat.Gif);
            if (format == RecordFormat.Cast)
            {
                throw new CliUsageException("record render writes a gif or an mp4.");
            }

            return new RenderRequest(input, path ?? Path.ChangeExtension(input, format.ToString().ToLowerInvariant()), format, renderOptions.Build(context, format, FullPath));
        });
    }

    // The format asked for, else the one the output's extension names; the two must agree.
    private static RecordFormat Format(string? format, string? output, RecordFormat fallback)
    {
        var extension = output is null ? null : Path.GetExtension(output).ToLowerInvariant();
        RecordFormat? named = extension switch
        {
            ".cast" => RecordFormat.Cast,
            ".gif" => RecordFormat.Gif,
            ".mp4" => RecordFormat.Mp4,
            _ => null,
        };
        RecordFormat? asked = format is null ? null : Enum.Parse<RecordFormat>(format, ignoreCase: true);
        if (asked is { } chosen && named is { } other && chosen != other)
        {
            throw new CliUsageException($"--format {format} does not match the extension of '{output}'.");
        }

        return asked ?? named ?? fallback;
    }

    /// <summary>
    /// The options that say how a GIF or MP4 is drawn.
    /// </summary>
    private sealed class RenderCliOptions
    {
        private readonly Option<double?> _speed = new("--speed")
        {
            Description = "GIF and MP4: play this much faster. Defaults to 1.",
            HelpName = "factor",
            CustomParser = static result =>
            {
                var text = result.Tokens[^1].Value;
                if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || value is not (>= RenderOptions.MinSpeed and <= RenderOptions.MaxSpeed))
                {
                    result.AddError(string.Create(CultureInfo.InvariantCulture, $"--speed must be a number between {RenderOptions.MinSpeed} and {RenderOptions.MaxSpeed}."));
                    return null;
                }

                return value;
            },
        };

        private readonly Option<TimeSpan?> _idleLimit = OptionalDurationOption("--idle-limit", "GIF and MP4: cut pauses longer than this. Defaults to 5s.");
        private readonly Option<int?> _fps = new("--fps")
        {
            Description = "GIF and MP4: at most this many frames a second. Defaults to 30.",
            CustomParser = static result => (int?)ParseNumber(result, "--fps", 1, RenderOptions.MaxFps),
        };

        private readonly Option<TimeSpan?> _lastFrame = OptionalDurationOption("--last-frame", "GIF and MP4: how long the last frame stays. Defaults to 3s.");
        private readonly Option<int?> _fontSize = new("--font-size")
        {
            Description = "GIF and MP4: the font size in pixels. Defaults to 15.",
            CustomParser = static result => (int?)ParseNumber(result, "--font-size", RenderOptions.MinFontSize, RenderOptions.MaxFontSize),
        };

        private readonly Option<string?> _font = new("--font") { Description = "GIF and MP4: a .ttf font for the text.", HelpName = "file" };
        private readonly Option<string?> _boldFont = new("--bold-font") { Description = "GIF and MP4: a .ttf font for bold text.", HelpName = "file" };
        private readonly Option<string?> _ffmpeg = new("--ffmpeg") { Description = "MP4: the ffmpeg to run. Defaults to $RAZORCONSOLE_FFMPEG, then the one on the PATH.", HelpName = "file" };

        public void AddTo(Command command)
        {
            foreach (var option in new Option[] { _speed, _idleLimit, _fps, _lastFrame, _fontSize, _font, _boldFont, _ffmpeg })
            {
                command.Add(option);
            }
        }

        public RenderOptions? Build(VerbContext context, RecordFormat format, Func<string, string> fullPath)
        {
            var speed = context.Get(_speed);
            var idleLimit = context.Get(_idleLimit);
            var fps = context.Get(_fps);
            var lastFrame = context.Get(_lastFrame);
            var fontSize = context.Get(_fontSize);
            var font = context.Get(_font) is { } regular ? fullPath(regular) : null;
            var boldFont = context.Get(_boldFont) is { } bold ? fullPath(bold) : null;
            var ffmpeg = context.Get(_ffmpeg) is { } program ? fullPath(program) : null;
            var given = speed is not null || idleLimit is not null || fps is not null || lastFrame is not null
                || fontSize is not null || font is not null || boldFont is not null || ffmpeg is not null;
            if (!given)
            {
                return null;
            }

            if (format == RecordFormat.Cast)
            {
                throw new CliUsageException("--speed, --idle-limit, --fps, --last-frame, --font, --bold-font, --font-size and --ffmpeg are for a gif or an mp4.");
            }

            if (idleLimit <= TimeSpan.Zero)
            {
                throw new CliUsageException("--idle-limit must be greater than 0.");
            }

            return new RenderOptions(
                speed ?? 1,
                idleLimit,
                fps ?? RenderOptions.DefaultFps,
                lastFrame,
                fontSize ?? RenderOptions.DefaultFontSize,
                font,
                boldFont,
                ffmpeg);
        }
    }

    private static Option<string?> ElementOption(string description)
        => new("--element") { Description = description, HelpName = "selector" };

    private static Argument<int?> CoordinateArgument(string name, ArgumentArity arity) => new(name)
    {
        Description = $"The zero-based {(name == "x" ? "column" : "row")}.",
        Arity = arity,
        CustomParser = result => (int?)ParseNumber(result, $"<{name}>", 0, int.MaxValue),
    };

    private static Option<int?> ButtonOption() => new("--button")
    {
        Description = "left (the default), middle or right.",
        HelpName = "button",
        CustomParser = static result =>
        {
            if (!CliValueParsers.TryParseButton(result.Tokens[^1].Value, out var button, out var error))
            {
                result.AddError(error);
            }

            return button;
        },
    };

    internal static bool TryParseLogLevel(string text, out LogLevel level)
        => Enum.TryParse(text, ignoreCase: true, out level)
            && Enum.IsDefined(level)
            && level != LogLevel.None
            && char.IsAsciiLetter(text[0]);

    private static List<KeyValuePair<string, string>> ParseEnvironment(ArgumentResult result)
    {
        var variables = new List<KeyValuePair<string, string>>();
        foreach (var token in result.Tokens)
        {
            if (!CliValueParsers.TryParseEnvironmentVariable(token.Value, out var variable, out var error))
            {
                result.AddError(error);
                return variables;
            }

            variables.Add(variable);
        }

        return variables;
    }

    private static List<ConsoleKeyInfo> ParseKeys(ArgumentResult result)
    {
        var keys = new List<ConsoleKeyInfo>();
        foreach (var token in result.Tokens)
        {
            if (!CliValueParsers.TryParseKey(token.Value, out var key, out var error))
            {
                result.AddError(error);
                return keys;
            }

            keys.Add(key);
        }

        return keys;
    }

    private static string? ParseEscapes(ArgumentResult result)
    {
        if (!CliValueParsers.TryDecodeEscapes(result.Tokens[^1].Value, out var value, out var error))
        {
            result.AddError(error);
        }

        return value;
    }

    private static DiagnosticsRegion? ParseRegion(ArgumentResult result)
    {
        if (!CliValueParsers.TryParseRegion(result.Tokens[^1].Value, out var region, out var error))
        {
            result.AddError(error);
        }

        return region;
    }

    /// <summary>
    /// The condition options of <c>wait</c> and <c>assert</c>. Each command gets its own instances, because an
    /// option belongs to one parent.
    /// </summary>
    private sealed class WaitOptions
    {
        private readonly Option<string?> _text = new("--text") { Description = "Text appears on the screen." };
        private readonly Option<string?> _regex = new("--regex") { Description = "A line on the screen matches this .NET regex.", HelpName = "pattern" };
        private readonly Option<string?> _gone = new("--gone") { Description = "Text is no longer on the screen.", HelpName = "text" };
        private readonly Option<TimeSpan?> _idle = OptionalDurationOption("--idle", "The output stays quiet this long.");
        private readonly Option<bool> _exit = new("--exit") { Description = "The app exits." };
        private readonly Option<string?> _element = ElementOption("An element matches this selector.");
        private readonly Option<string?> _focus = new("--focus") { Description = "The element with this key has focus.", HelpName = "key" };
        private readonly Option<string?> _route = new("--route") { Description = "The current route is this URI.", HelpName = "uri" };

        public WaitOptions()
        {
            _regex.Validators.Add(static result =>
            {
                if (result.GetValueOrDefault<string?>() is not { } pattern)
                {
                    return;
                }

                try
                {
                    _ = new Regex(pattern, RegexOptions.None, TimeSpan.FromSeconds(1));
                }
                catch (ArgumentException exception)
                {
                    result.AddError($"--regex: {exception.Message}");
                }
            });
        }

        public void AddTo(Command command)
        {
            command.Add(_text);
            command.Add(_regex);
            command.Add(_gone);
            command.Add(_idle);
            command.Add(_exit);
            command.Add(_element);
            command.Add(_focus);
            command.Add(_route);
        }

        public WaitCondition Build(VerbContext context)
        {
            var text = context.Get(_text);
            var regex = context.Get(_regex);
            var gone = context.Get(_gone);
            var idle = context.Get(_idle);
            var exit = context.Get(_exit);
            var element = context.Get(_element);
            var focus = context.Get(_focus);
            var route = context.Get(_route);
            var conditions = new List<WaitCondition>();
            if (text is not null)
            {
                conditions.Add(new WaitCondition(WaitConditionKind.Text, text));
            }

            if (regex is not null)
            {
                conditions.Add(new WaitCondition(WaitConditionKind.Regex, regex));
            }

            if (gone is not null)
            {
                conditions.Add(new WaitCondition(WaitConditionKind.Gone, gone));
            }

            if (idle is not null)
            {
                conditions.Add(new WaitCondition(WaitConditionKind.Idle, Idle: idle));
            }

            if (exit)
            {
                conditions.Add(new WaitCondition(WaitConditionKind.Exit));
            }

            if (element is not null)
            {
                conditions.Add(new WaitCondition(WaitConditionKind.Element, element));
            }

            if (focus is not null)
            {
                conditions.Add(new WaitCondition(WaitConditionKind.Focus, focus));
            }

            if (route is not null)
            {
                conditions.Add(new WaitCondition(WaitConditionKind.Route, route));
            }

            return conditions.Count == 1
                ? conditions[0]
                : throw new CliUsageException("Give exactly one condition: --text, --regex, --gone, --idle, --exit, --element, --focus or --route.");
        }
    }
}
