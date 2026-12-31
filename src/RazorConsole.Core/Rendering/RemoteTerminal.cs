// Copyright (c) RazorConsole. All rights reserved.

using System.Diagnostics;
using System.Globalization;
using RazorConsole.Core.Input;

namespace RazorConsole.Core.Rendering;

/// <summary>
/// The terminal of an app that has none of its own: <c>razorconsole dev</c> shows its frames, sends its input and sets
/// its size through the diagnostics endpoint. The app's own console stays untouched.
/// </summary>
/// <param name="size">The size to start with.</param>
internal sealed class RemoteTerminal(TerminalSize size) : ITerminal
{
    /// <summary>
    /// Asks for this terminal, with the size to start with as <c>&lt;width&gt;x&lt;height&gt;</c>.
    /// </summary>
    public const string EnvironmentVariableName = "RAZORCONSOLE_REMOTE_TERMINAL";

    private readonly Lock _sync = new();
    private TerminalSize _size = size;

    public event Action<TerminalSize>? Resized;

    public TerminalSize Size
    {
        get
        {
            lock (_sync)
            {
                return _size;
            }
        }
    }

    public bool KeepsLastFrameAfterDispose => false;

    /// <summary>None: input arrives through the diagnostics endpoint.</summary>
    public ITerminalInput Input => ITerminalInput.None;

    public ITerminalActions Actions { get; } = new RemoteActions();

    /// <summary>
    /// Reads the size to start with from the environment, or returns <see langword="null"/> when no remote terminal is
    /// asked for.
    /// </summary>
    public static RemoteTerminal? FromEnvironment() => Parse(Environment.GetEnvironmentVariable(EnvironmentVariableName));

    internal static RemoteTerminal? Parse(string? value)
        => value?.Split('x') is [var width, var height]
            && int.TryParse(width, NumberStyles.None, CultureInfo.InvariantCulture, out var columns)
            && int.TryParse(height, NumberStyles.None, CultureInfo.InvariantCulture, out var rows)
            && columns > 0
            && rows > 0
                ? new RemoteTerminal(new TerminalSize(columns, rows))
                : null;

    public void Resize(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        var size = new TerminalSize(width, height);
        lock (_sync)
        {
            if (_size == size)
            {
                return;
            }

            _size = size;
        }

        Resized?.Invoke(size);
    }

    /// <summary>Nothing to do: the diagnostics endpoint hands out the frames.</summary>
    public ValueTask PresentAsync(TerminalFrame frame, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private sealed class RemoteActions : ITerminalActions
    {
        // The clipboard belongs to the terminal that shows the app, which this process cannot reach.
        public void Copy(string text)
        {
        }

        public void OpenLink(string link)
        {
            if (Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http")
            {
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            }
        }
    }
}
