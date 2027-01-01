// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Cli.Dev;
using RazorConsole.Core.Diagnostics.Protocol;
using RazorConsole.Core.Input;

namespace RazorConsole.Cli.Operations;

/// <summary>
/// What one command asks for. The verbs only build these; the operations run them, so a future MCP server can map
/// its tools onto the same records without System.CommandLine.
/// </summary>
internal abstract record CliRequest;

/// <summary>
/// Options shared by every command. <see cref="Session"/> is the name from <c>--session</c> or
/// <c>RAZORCONSOLE_SESSION</c>; the operations fall back to the current session when it is <see langword="null"/>.
/// </summary>
/// <param name="Json">Whether the result is written as one JSON object instead of text.</param>
/// <param name="Session">The session the command targets, or <see langword="null"/> for the current one.</param>
/// <param name="Timeout">How long waits and other blocking operations may take.</param>
internal sealed record CliGlobalOptions(bool Json, string? Session, TimeSpan Timeout)
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);
}

internal enum StartTargetKind
{
    Exe,
    Dll,
    Project,
}

/// <param name="Name">The session name, or <see langword="null"/> to pick one.</param>
/// <param name="TargetKind">Whether <paramref name="TargetPath"/> is an executable, an assembly or a project directory.</param>
/// <param name="TargetPath">The full path of the program, assembly or project.</param>
/// <param name="Arguments">The application's arguments (everything after <c>--</c>).</param>
/// <param name="Width">The terminal width in columns.</param>
/// <param name="Height">The terminal height in rows.</param>
/// <param name="Environment">Environment variable overrides.</param>
/// <param name="WorkingDirectory">The full path of the working directory, or <see langword="null"/> for the default.</param>
/// <param name="TerminalType">The <c>TERM</c> value on Linux and macOS.</param>
/// <param name="NoWait">Whether to return without waiting for the first frame.</param>
/// <param name="Framework">For a project, the target framework to build and run with, or <see langword="null"/> to pick one.</param>
/// <param name="Configuration">For a project, the build configuration to build and run with, or <see langword="null"/> for Debug.</param>
/// <param name="NoUi">Whether to leave the dev UI off if it does not run yet.</param>
internal sealed record StartRequest(
    string? Name,
    StartTargetKind TargetKind,
    string TargetPath,
    IReadOnlyList<string> Arguments,
    int Width,
    int Height,
    IReadOnlyDictionary<string, string> Environment,
    string? WorkingDirectory,
    string TerminalType,
    bool NoWait,
    string? Framework = null,
    string? Configuration = null,
    bool NoUi = false) : CliRequest
{
    public const int DefaultWidth = 120;
    public const int DefaultHeight = 40;
    public const string DefaultTerminalType = "xterm-256color";
}

/// <summary>
/// Develops an app: keeps it built and running in a session, with a dev console in the terminal.
/// </summary>
/// <param name="TargetKind">What <paramref name="TargetPath"/> is.</param>
/// <param name="TargetPath">The full path of the program, assembly or project.</param>
/// <param name="Arguments">The application's arguments.</param>
/// <param name="Environment">Environment variable overrides.</param>
/// <param name="WorkingDirectory">The app's working directory, or <see langword="null"/> for the default.</param>
/// <param name="Framework">For a project, the target framework, or <see langword="null"/> to pick one.</param>
/// <param name="Configuration">For a project, the build configuration, or <see langword="null"/> for Debug.</param>
/// <param name="Width">The app's terminal width, or <see langword="null"/> for the dev console's.</param>
/// <param name="Height">The app's terminal height, or <see langword="null"/> for the dev console's.</param>
/// <param name="NoWatch">Whether file changes are ignored.</param>
/// <param name="NoUi">Whether to leave the dev UI off if it does not run yet.</param>
/// <param name="Open">Whether to open the dev UI in a browser.</param>
/// <param name="Keep">Whether the session outlives the dev console.</param>
/// <param name="Escape">The key that takes the terminal back from the app, or <see langword="null"/> for the default.</param>
internal sealed record DevRequest(
    StartTargetKind TargetKind,
    string TargetPath,
    IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string> Environment,
    string? WorkingDirectory = null,
    string? Framework = null,
    string? Configuration = null,
    int? Width = null,
    int? Height = null,
    bool NoWatch = false,
    bool NoUi = false,
    bool Open = false,
    bool Keep = false,
    EscapeKey? Escape = null) : CliRequest
{
    public EscapeKey EscapeKey => Escape ?? EscapeKey.Default;

    private const int MaxSessionLength = 40;

    /// <summary>
    /// The name of the project, assembly or executable.
    /// </summary>
    public string DisplayName
    {
        get
        {
            var file = TargetKind == StartTargetKind.Project && Directory.Exists(TargetPath)
                ? Directory.EnumerateFiles(TargetPath, "*.*proj").FirstOrDefault() ?? TargetPath + ".csproj"
                : TargetPath;
            return Path.GetFileNameWithoutExtension(file);
        }
    }

    /// <summary>
    /// The session's name when the user gives none: the app's name in lower case.
    /// </summary>
    public string DefaultSession
    {
        get
        {
            var name = string.Concat(DisplayName.ToLowerInvariant().Select(static c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '-')).TrimStart('.', '_', '-');
            return name.Length switch
            {
                0 => "app",
                > MaxSessionLength => name[..MaxSessionLength],
                _ => name,
            };
        }
    }
}

internal sealed record StopRequest(string? Name, TimeSpan Timeout) : CliRequest
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);
}

internal sealed record RestartRequest(string? Name) : CliRequest;

internal sealed record ResizeRequest(int Width, int Height) : CliRequest;

internal sealed record ListRequest : CliRequest;

/// <summary>
/// Lists the running apps that <c>attach</c> can reach.
/// </summary>
internal sealed record AppsRequest : CliRequest;

internal sealed record UseRequest(string Name) : CliRequest;

internal sealed record AttachRequest(int ProcessId, string? Name, bool NoUi = false) : CliRequest;

internal sealed record DetachRequest(string? Name) : CliRequest;

/// <param name="Keys">The key presses, in order.</param>
/// <param name="Element">A selector to focus first, or <see langword="null"/> to send to whatever has focus.</param>
internal sealed record KeysRequest(IReadOnlyList<ConsoleKeyInfo> Keys, string? Element) : CliRequest;

internal sealed record TypeRequest(string Text) : CliRequest;

internal sealed record PasteRequest(string Text) : CliRequest;

/// <param name="Data">The terminal input with its escapes already decoded.</param>
internal sealed record RawRequest(string Data) : CliRequest;

/// <summary>
/// A click on exactly one target: a cell (<see cref="X"/>, <see cref="Y"/>), the <see cref="Nth"/> occurrence of
/// <see cref="Text"/> on the screen, or the element matched by <see cref="Element"/>.
/// </summary>
/// <param name="X">The zero-based column, with <paramref name="Y"/>.</param>
/// <param name="Y">The zero-based row, with <paramref name="X"/>.</param>
/// <param name="Text">Text to find on the screen.</param>
/// <param name="Nth">Which occurrence of <paramref name="Text"/> to click, from 1.</param>
/// <param name="Element">A selector resolved through the app layer.</param>
/// <param name="Button">The button in DOM numbering: 0 left, 1 middle, 2 right.</param>
/// <param name="Double">Whether to click twice.</param>
internal sealed record ClickRequest(int? X, int? Y, string? Text, int Nth, string? Element, int Button, bool Double) : CliRequest;

/// <param name="Kind">What the mouse does.</param>
/// <param name="X">The zero-based column.</param>
/// <param name="Y">The zero-based row.</param>
/// <param name="Button">The button in DOM numbering: 0 left, 1 middle, 2 right.</param>
/// <param name="Delta">For a wheel event, the rows to scroll: positive down, negative up.</param>
internal sealed record MouseRequest(TerminalMouseKind Kind, int X, int Y, int Button, int Delta) : CliRequest;

internal enum ScreenFormat
{
    Text,
    Ansi,
    Json,
    Svg,
    Png,
}

/// <param name="Format">How the screen is returned.</param>
/// <param name="Region">Only this part of the screen.</param>
/// <param name="OutputPath">With an image format: the file to write instead of printing the image (a PNG needs it on the command line).</param>
internal sealed record ScreenRequest(ScreenFormat Format, DiagnosticsRegion? Region, string? OutputPath = null) : CliRequest;

internal enum RecordAction
{
    Start,
    Stop,
    Save,
}

internal enum RecordFormat
{
    Cast,
    Gif,
    Mp4,
}

/// <summary>
/// How a recording is drawn as a GIF or MP4.
/// </summary>
/// <param name="Speed">How much faster than it was recorded.</param>
/// <param name="IdleLimit">Pauses longer than this are cut to it; <see langword="null"/> for the default.</param>
/// <param name="Fps">How many frames a second at most.</param>
/// <param name="LastFrameDuration">How long the last frame stays; <see langword="null"/> for the default.</param>
/// <param name="FontSize">The font size in pixels.</param>
/// <param name="FontPath">A TrueType font for the text, or <see langword="null"/> for the embedded one.</param>
/// <param name="BoldFontPath">A TrueType font for bold text.</param>
/// <param name="FfmpegPath">The <c>ffmpeg</c> to use for MP4.</param>
internal sealed record RenderOptions(
    double Speed = 1,
    TimeSpan? IdleLimit = null,
    int Fps = RenderOptions.DefaultFps,
    TimeSpan? LastFrameDuration = null,
    int FontSize = RenderOptions.DefaultFontSize,
    string? FontPath = null,
    string? BoldFontPath = null,
    string? FfmpegPath = null)
{
    public const int DefaultFps = 30;
    public const int MaxFps = 50;
    public const int DefaultFontSize = 15;
    public const int MinFontSize = 8;
    public const int MaxFontSize = 72;
    public const double MinSpeed = 0.1;
    public const double MaxSpeed = 100;

    public TimeSpan LastFrame => LastFrameDuration ?? TimeSpan.FromSeconds(3);
}

/// <param name="Action">Start a recording, stop it, or save the last stretch of the session.</param>
/// <param name="Last">For <see cref="RecordAction.Save"/>: how far back the recording starts.</param>
/// <param name="OutputPath">The absolute file to write; without it the host chooses one.</param>
/// <param name="Format">The file to write: the recording itself, or a GIF or MP4 of it.</param>
/// <param name="Render">How a GIF or MP4 is drawn; <see langword="null"/> for the defaults.</param>
internal sealed record RecordRequest(RecordAction Action, TimeSpan? Last = null, string? OutputPath = null, RecordFormat Format = RecordFormat.Cast, RenderOptions? Render = null) : CliRequest;

/// <summary>
/// Draws an existing asciicast file as a GIF or MP4; it needs no session.
/// </summary>
/// <param name="InputPath">The full path of the asciicast file.</param>
/// <param name="OutputPath">The full path of the file to write.</param>
/// <param name="Format">GIF or MP4.</param>
/// <param name="Render">How it is drawn; <see langword="null"/> for the defaults.</param>
internal sealed record RenderRequest(string InputPath, string OutputPath, RecordFormat Format, RenderOptions? Render = null) : CliRequest;

internal sealed record FramesRequest(int Last) : CliRequest
{
    /// <summary>
    /// How many frames a PTY session keeps (<c>PtyTerminal.Frames</c>).
    /// </summary>
    public const int MaxFrames = 50;
}

internal sealed record DiffRequest(long? From, long? To) : CliRequest;

internal sealed record OutputRequest(long? Since, int? MaxBytes) : CliRequest;

internal enum WaitConditionKind
{
    Text,
    Regex,
    Gone,
    Idle,
    Exit,
    Element,
    Focus,
    Route,
}

/// <summary>
/// One condition for <c>wait</c> and <c>assert</c>.
/// </summary>
/// <param name="Kind">What is checked.</param>
/// <param name="Value">The text, pattern, selector, focus key or route; <see langword="null"/> for <c>idle</c> and <c>exit</c>.</param>
/// <param name="Idle">For <c>idle</c>, how long the output must stay quiet.</param>
internal sealed record WaitCondition(WaitConditionKind Kind, string? Value = null, TimeSpan? Idle = null);

internal sealed record WaitRequest(WaitCondition Condition) : CliRequest;

internal sealed record AssertRequest(WaitCondition Condition, bool Not) : CliRequest;

internal sealed record TreeRequest(string? Selector, int? Depth, bool IncludeText, bool IncludeLayout) : CliRequest;

internal sealed record FindRequest(string Selector, bool FirstOnly) : CliRequest;

internal sealed record InspectRequest(string Selector) : CliRequest;

internal sealed record InspectAtRequest(int X, int Y) : CliRequest;

internal enum FocusAction
{
    List,
    Set,
    Next,
    Previous,
}

/// <param name="Action">What to do with focus.</param>
/// <param name="Key">The focus key for <see cref="FocusAction.Set"/>.</param>
internal sealed record FocusRequest(FocusAction Action, string? Key) : CliRequest;

internal sealed record RouteRequest(string? Go) : CliRequest;

internal sealed record ErrorsRequest(long? Since, bool Follow) : CliRequest;

internal sealed record LogsRequest(long? Since, string? Level, string? Category, bool Follow) : CliRequest;

/// <param name="VisibleOnly">Leave out the elements that are not on screen.</param>
internal sealed record ElementsRequest(bool VisibleOnly) : CliRequest;

internal sealed record EventsRequest(long? Since, bool Follow) : CliRequest;

internal sealed record StatsRequest : CliRequest;

internal sealed record DoctorRequest(bool Fix) : CliRequest;

internal sealed record HostStatusRequest : CliRequest;

internal sealed record HostStopRequest : CliRequest;

/// <summary>
/// Serves the operations as an MCP server over stdio (the <c>mcp</c> verb). It runs in this process, not in the host.
/// </summary>
internal sealed record McpRequest : CliRequest;

/// <summary>
/// Runs the session host in this process (the hidden <c>__host</c> verb).
/// </summary>
/// <param name="IdleTimeout">How long the host stays up with no sessions and no clients.</param>
internal sealed record HostRunRequest(TimeSpan IdleTimeout) : CliRequest
{
    public static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromMinutes(10);
}
