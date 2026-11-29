// Copyright (c) RazorConsole. All rights reserved.

namespace RazorConsole.Core.Input;

/// <summary>
/// Where a terminal's input comes from: it reads the terminal and posts decoded input events to the app.
/// </summary>
public interface ITerminalInput
{
    /// <summary>An input that never posts anything, for a terminal without input of its own.</summary>
    static ITerminalInput None { get; } = new NoTerminalInput();

    /// <summary>
    /// Reads input and posts every event to <paramref name="post"/>, in order, until <paramref name="cancellationToken"/>
    /// is cancelled or the input ends (the terminal went away). Posting never blocks. The returned task completes when
    /// reading stopped; cancellation completes it without an exception.
    /// </summary>
    Task RunAsync(Action<TerminalInputEvent> post, CancellationToken cancellationToken);

    private sealed class NoTerminalInput : ITerminalInput
    {
        public async Task RunAsync(Action<TerminalInputEvent> post, CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
        }
    }
}
