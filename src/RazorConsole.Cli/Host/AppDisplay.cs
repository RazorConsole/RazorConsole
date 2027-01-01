// Copyright (c) RazorConsole. All rights reserved.

using System.Text.Json;
using RazorConsole.Core.Diagnostics.Protocol;
using RazorConsole.Testing;
using RazorConsole.Testing.Vt;

namespace RazorConsole.Cli.Host;

/// <summary>
/// The terminal of an app that the host did not start, rebuilt from the frames its diagnostics endpoint reports.
/// </summary>
/// <remarks>
/// It follows the app only while someone looks: each <see cref="Look"/> keeps it going for <see cref="Linger"/>. It uses
/// one connection of its own, because the app holds an answer back until there is a new frame. All viewers share it.
/// </remarks>
/// <param name="locate">Finds the app, which may be another process each time.</param>
/// <param name="recorder">Records the terminal. A recording can start in the past, so with one it always follows the
/// app.</param>
internal sealed class AppDisplay(Func<DiagnosticsDiscoveryInfo?> locate, SessionRecorder? recorder = null) : IMirrorSource, IAsyncDisposable
{
    private const int WaitMilliseconds = 500;
    private const string AlternateScreen = "\u001b[?1049h";
    private const string MouseReporting = "\u001b[?1003h\u001b[?1006h";
    private static readonly TimeSpan Linger = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(500);

    private readonly object _sync = new();
    private readonly CancellationTokenSource _disposed = new();
    private VtEmulator? _emulator;
    private OutputRing? _output;
    private Task _following = Task.CompletedTask;
    private long _lookedAt;

    /// <summary>
    /// Whether the app's RazorConsole version cannot report its frames.
    /// </summary>
    public bool IsUnsupported { get; private set; }

    public OutputRing? Output
    {
        get
        {
            lock (_sync)
            {
                return _output;
            }
        }
    }

    public (int Width, int Height) Size
    {
        get
        {
            lock (_sync)
            {
                return _emulator is { } emulator ? (emulator.Width, emulator.Height) : default;
            }
        }
    }

    /// <summary>
    /// Keeps the display up to date for a while.
    /// </summary>
    public void Look()
    {
        lock (_sync)
        {
            _lookedAt = Environment.TickCount64;
            if (_following.IsCompleted && !IsUnsupported && !_disposed.IsCancellationRequested)
            {
                _following = Task.Run(FollowAsync);
            }
        }
    }

    public bool ReadSnapshot(OutputRing output, out PtyTerminalSnapshot snapshot)
    {
        lock (_sync)
        {
            var emulator = _emulator ?? throw new InvalidOperationException("There is no screen yet.");
            snapshot = new PtyTerminalSnapshot(emulator.CreateFrame(0, DateTimeOffset.UtcNow), emulator.ApplicationCursorKeys, emulator.FocusReporting, output.End);
            return emulator.AtSequenceBoundary;
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task following;
        lock (_sync)
        {
            _disposed.Cancel();
            following = _following;
        }

        await following.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _disposed.Dispose();
    }

    private bool IsWatched()
    {
        if (recorder is not null)
        {
            return true;
        }

        lock (_sync)
        {
            return Environment.TickCount64 - _lookedAt < Linger.TotalMilliseconds;
        }
    }

    private async Task FollowAsync()
    {
        while (IsWatched())
        {
            try
            {
                if (locate() is { } app && await AppLink.TryConnectAsync(app, HostFiles.ToolVersion, _disposed.Token).ConfigureAwait(false) is { } link)
                {
                    await using (link.ConfigureAwait(false))
                    {
                        if (!link.Supports(DiagnosticsAppMethods.Display))
                        {
                            IsUnsupported = true;
                            return;
                        }

                        await FollowAsync(link).ConfigureAwait(false);
                    }
                }
            }
            catch (DiagnosticsProtocolException)
            {
                // The app ended or is stuck. The next attempt starts with a whole screen again.
            }

            await Task.Delay(RetryInterval, _disposed.Token).ConfigureAwait(false);
        }
    }

    private async Task FollowAsync(AppLink link)
    {
        var parameters = JsonSerializer.SerializeToElement(new DisplayParams(WaitMilliseconds), DiagnosticsJsonContext.Default.DisplayParams);
        while (IsWatched())
        {
            var result = await link.CallAsync(DiagnosticsAppMethods.Display, parameters, CallTimeout, _disposed.Token).ConfigureAwait(false);
            Show(AppLayer.Deserialize(result, DiagnosticsJsonContext.Default.DisplayResult, DiagnosticsAppMethods.Display));
        }
    }

    private void Show(DisplayResult display)
    {
        if (display.Output is not { } output)
        {
            return;
        }

        lock (_sync)
        {
            if (display.Full || _emulator is null || _output is null)
            {
                _emulator = new VtEmulator(display.Width, display.Height);
                _output = new OutputRing();
                output = AlternateScreen + (display.MouseEvents ? MouseReporting : string.Empty) + output;
                _emulator.Feed(output);
                recorder?.Restart(display.Width, display.Height);
                recorder?.Output(output);
                return;
            }

            _emulator.Feed(output);
            _output.Append(output);
            recorder?.Output(output);
        }
    }
}
