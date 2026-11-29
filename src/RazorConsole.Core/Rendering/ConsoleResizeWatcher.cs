// Copyright (c) RazorConsole. All rights reserved.

namespace RazorConsole.Core.Rendering;

/// <summary>
/// Watches the size of the process's console: on SIGWINCH (debounced) on Unix, by polling on Windows. Reports each size
/// that differs from the last one it reported.
/// </summary>
internal sealed class ConsoleResizeWatcher : IDisposable
{
    public static readonly TimeSpan CheckInterval = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan CheckDebounce = TimeSpan.FromMilliseconds(100);

    private readonly Func<TerminalSize> _read;
    private readonly Action<TerminalSize> _resized;
    private readonly Lock _sync = new();
    private TerminalSize _size;
    private IDisposable? _posixRegistration;
    private CancellationTokenSource? _poll;
    private CancellationTokenSource? _debounce;
    private bool _disposed;

    /// <param name="read">Reads the console's current size.</param>
    /// <param name="resized">Called with each new size.</param>
    public ConsoleResizeWatcher(Func<TerminalSize> read, Action<TerminalSize> resized)
    {
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _resized = resized ?? throw new ArgumentNullException(nameof(resized));
        _size = read();

        if (OperatingSystem.IsBrowser())
        {
            return;
        }

        if (!OperatingSystem.IsWindows())
        {
            _posixRegistration = System.Runtime.InteropServices.PosixSignalRegistration.Create(
                System.Runtime.InteropServices.PosixSignal.SIGWINCH,
                _ => RequestDebouncedCheck());
            return;
        }

        _poll = new CancellationTokenSource();
        _ = PollAsync(_poll.Token);
    }

    private void RequestDebouncedCheck()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _debounce?.Cancel();
            _debounce?.Dispose();
            _debounce = new CancellationTokenSource();
            var token = _debounce.Token;
            Task.Delay(CheckDebounce, token).ContinueWith(
                _ => Check(),
                token,
                TaskContinuationOptions.OnlyOnRanToCompletion,
                TaskScheduler.Default);
        }
    }

    private async Task PollAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(CheckInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                Check();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void Check()
    {
        var size = _read();
        lock (_sync)
        {
            if (_disposed || size == _size)
            {
                return;
            }

            _size = size;
        }

        _resized(size);
    }

    public void Dispose()
    {
        CancellationTokenSource? poll;
        CancellationTokenSource? debounce;
        IDisposable? registration;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            poll = _poll;
            debounce = _debounce;
            registration = _posixRegistration;
            _poll = _debounce = null;
            _posixRegistration = null;
        }

        registration?.Dispose();
        poll?.Cancel();
        poll?.Dispose();
        debounce?.Cancel();
        debounce?.Dispose();
    }
}
