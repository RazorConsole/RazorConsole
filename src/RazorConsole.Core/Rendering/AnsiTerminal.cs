// Copyright (c) RazorConsole. All rights reserved.

using RazorConsole.Core.Input;
using Spectre.Console;
using static RazorConsole.Core.Utilities.AnsiSequences;

namespace RazorConsole.Core.Rendering;

/// <summary>
/// A terminal backend that writes frames as ANSI to a Spectre.Console <see cref="IAnsiConsole"/>.
/// </summary>
/// <remarks>
/// It enters the alternate screen buffer (and mouse reporting) with the first frame and leaves it when disposed. Frames
/// are encoded by <see cref="AnsiFrameEncoder"/>, which writes only the cells that changed since the last frame, for the
/// console's size, color system and hyperlink support. Its size is the console profile's; resizes are watched only
/// while something listens to <see cref="Resized"/>, and only when the console is the process's own.
/// </remarks>
internal sealed class AnsiTerminal : ITerminal
{
    private readonly ConsoleLiveDisplayOptions _options;
    private readonly IAnsiConsole _ansiConsole;
    private readonly bool _useAlternateScreenBuffer;
    private readonly AnsiFrameEncoder _encoder;
    private readonly bool _watchesResizes;
    private readonly Lock _resizeSync = new();
    private Action<TerminalSize>? _resized;
    private ConsoleResizeWatcher? _resizeWatcher;
    private bool _alternateScreenBufferActive;
    private bool _cursorHidden;
    private bool _disposed;

    /// <param name="options">How frames are shown: alternate screen buffer, mouse reporting, cursor.</param>
    /// <param name="ansiConsole">The console frames are written to.</param>
    /// <param name="input">The console's input; <see cref="ITerminalInput.None"/> when omitted.</param>
    /// <param name="actions">The console's actions; OSC 52 copy and the system's browser when omitted.</param>
    /// <param name="watchResizes">Whether <see cref="Resized"/> watches the process's console for resizes.</param>
    public AnsiTerminal(
        ConsoleLiveDisplayOptions options,
        IAnsiConsole ansiConsole,
        ITerminalInput? input = null,
        ITerminalActions? actions = null,
        bool watchResizes = false)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _ansiConsole = ansiConsole ?? throw new ArgumentNullException(nameof(ansiConsole));
        _useAlternateScreenBuffer = options.UseAlternateScreenBuffer || options.EnableMouseEvents;
        _encoder = new AnsiFrameEncoder(hideCursor: options.HideCursor);
        Input = input ?? ITerminalInput.None;
        Actions = actions ?? new TerminalActions();
        _watchesResizes = watchResizes;
    }

    public TerminalSize Size => new(_ansiConsole.Profile.Width, _ansiConsole.Profile.Height);

    public event Action<TerminalSize>? Resized
    {
        add
        {
            lock (_resizeSync)
            {
                _resized += value;
                if (_watchesResizes && !_disposed && _resizeWatcher is null && _resized is not null)
                {
                    _resizeWatcher = new ConsoleResizeWatcher(() => Size, size => _resized?.Invoke(size));
                }
            }
        }

        remove
        {
            lock (_resizeSync)
            {
                _resized -= value;
                if (_resized is null)
                {
                    _resizeWatcher?.Dispose();
                    _resizeWatcher = null;
                }
            }
        }
    }

    public ITerminalInput Input { get; }

    public ITerminalActions Actions { get; }

    /// <summary>
    /// Without the alternate screen buffer the last frame stays on the terminal after the app exits; with it, leaving
    /// the buffer restores the screen.
    /// </summary>
    public bool KeepsLastFrameAfterDispose => !_useAlternateScreenBuffer;

    public ValueTask PresentAsync(TerminalFrame frame, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);

        var profile = _ansiConsole.Profile;
        var text = _encoder.Encode(
            frame,
            profile.Width,
            profile.Height,
            new AnsiOutputCapabilities(profile.Capabilities.ColorSystem, profile.Capabilities.Links));

        EnterAlternateScreenBufferIfNeeded();
        _cursorHidden = _options.HideCursor;
        WriteFrame(text);
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Undoes what the first frame turned on: the alternate screen buffer, mouse reporting and the hidden cursor.
    /// </summary>
    public ValueTask DisposeAsync()
    {
        lock (_resizeSync)
        {
            if (_disposed)
            {
                return ValueTask.CompletedTask;
            }

            _disposed = true;
            _resizeWatcher?.Dispose();
            _resizeWatcher = null;
        }

        LeaveAlternateScreenBuffer();
        if (_cursorHidden)
        {
            // Leaving the alternate screen buffer does not bring the cursor back.
            _cursorHidden = false;
            try
            {
                _ansiConsole.Write(new ControlCode(SM(DECTCEM)));
            }
            catch (IOException)
            {
                // The terminal is gone, and its cursor with it.
            }
        }

        return ValueTask.CompletedTask;
    }

    private void WriteFrame(string text)
    {
        try
        {
            try
            {
                if (_options.EnableSynchronizedUpdates)
                {
                    _ansiConsole.Write(new ControlCode(SM(SynchronizedOutput)));
                }

                _ansiConsole.Write(new ControlCode(text));
            }
            finally
            {
                if (_options.EnableSynchronizedUpdates)
                {
                    _ansiConsole.Write(new ControlCode(RM(SynchronizedOutput)));
                }
            }
        }
        catch
        {
            // Part of the frame may have reached the terminal: redraw everything with the next frame.
            _encoder.Invalidate();
            throw;
        }
    }

    private void EnterAlternateScreenBufferIfNeeded()
    {
        if (!_useAlternateScreenBuffer || _alternateScreenBufferActive)
        {
            return;
        }

        _ansiConsole.Write(new ControlCode(SM(DECALTSCR)));
        if (_options.EnableMouseEvents)
        {
            _ansiConsole.Write(new ControlCode("\u001b[?1003h\u001b[?1006h"));
        }
        _alternateScreenBufferActive = true;
    }

    private void LeaveAlternateScreenBuffer()
    {
        if (!_alternateScreenBufferActive)
        {
            return;
        }

        if (_options.EnableMouseEvents)
        {
            _ansiConsole.Write(new ControlCode("\u001b[?1003l\u001b[?1006l"));
        }
        _ansiConsole.Write(new ControlCode(RM(DECALTSCR)));
        _alternateScreenBufferActive = false;
    }
}
