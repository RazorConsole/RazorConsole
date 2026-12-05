// Copyright (c) RazorConsole. All rights reserved.

using Spectre.Console;

namespace RazorConsole.Core.Rendering;

/// <summary>
/// The terminal size the app is laid out for. It follows an <see cref="ITerminal"/> (<see cref="Follow"/>), or is set
/// directly by hosts that resize it themselves.
/// </summary>
internal sealed class TerminalMonitor : ITerminalViewport, IDisposable
{
    private readonly Lock _sync = new();
    private int _width;
    private int _height;
    private ITerminal? _followed;

    public event Action? OnResized;

    public int Width => _width;

    public int Height => _height;

    /// <summary>Starts with the size of the process's console (none in the browser).</summary>
    public TerminalMonitor()
    {
        if (!OperatingSystem.IsBrowser())
        {
            _width = AnsiConsole.Console.Profile.Width;
            _height = AnsiConsole.Console.Profile.Height;
        }
    }

    internal TerminalMonitor(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        _width = width;
        _height = height;
    }

    /// <summary>
    /// Takes the size of <paramref name="terminal"/>, and when <paramref name="trackResizes"/> is set, every size it
    /// reports after a resize, until disposed or until it follows another terminal.
    /// </summary>
    public void Follow(ITerminal terminal, bool trackResizes)
    {
        ArgumentNullException.ThrowIfNull(terminal);
        Unfollow();

        // Subscribe before reading the size: a resize in between then only repeats a Resize, instead of being lost.
        if (trackResizes)
        {
            lock (_sync)
            {
                _followed = terminal;
            }

            terminal.Resized += OnTerminalResized;
        }

        var size = terminal.Size;
        if (size.Width > 0 && size.Height > 0)
        {
            Resize(size.Width, size.Height);
        }
    }

    internal void Resize(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        lock (_sync)
        {
            if (_width == width && _height == height)
            {
                return;
            }

            _width = width;
            _height = height;
        }

        OnResized?.Invoke();
    }

    public void Dispose() => Unfollow();

    private void OnTerminalResized(TerminalSize size)
    {
        if (size.Width > 0 && size.Height > 0)
        {
            Resize(size.Width, size.Height);
        }
    }

    private void Unfollow()
    {
        ITerminal? followed;
        lock (_sync)
        {
            followed = _followed;
            _followed = null;
        }

        if (followed is not null)
        {
            followed.Resized -= OnTerminalResized;
        }
    }
}
