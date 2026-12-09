// Copyright (c) RazorConsole. All rights reserved.

using System.ComponentModel;
using Microsoft.AspNetCore.Components.Web;
using RazorConsole.Core.Controllers;
using RazorConsole.Core.Rendering;
using RazorConsole.Core.Vdom;

namespace RazorConsole.Core.Focus;

/// <summary>
/// Tracks which element of the current render has the focus, and moves it.
/// </summary>
/// <remarks>
/// <para>
/// Focus works like it does in a browser. The focus is one element of the rendered tree, held by its node identity
/// (<see cref="VNode.ID"/>), the way <c>document.activeElement</c> holds a DOM node: an element that a render keeps
/// keeps the focus, wherever it moves. The Tab order is worked out from the current tree when it is needed, and focus
/// events go to the focused node of the current render.
/// </para>
/// <para>
/// The manager tracks the renderer (<see cref="IRenderTracker"/>): it gets each render on the renderer's dispatcher,
/// in the work item that records it, so it always has the render that events are dispatched to. When a render removes
/// the focused element, the focus moves to the first focusable element of that render.
/// </para>
/// </remarks>
public sealed class FocusManager : IRenderTracker
{
    private readonly IFocusEventDispatcher? _eventDispatcher;
    private readonly Lock _sync = new();

    // The tree of the latest render, and its focus targets in focus order, worked out the first time they are needed.
    private VNode? _root;
    private List<FocusTarget>? _targets;

    // A node of _root, or null when nothing has the focus.
    private FocusTarget? _focused;

    // A FocusAsync key whose element has not rendered yet: it gets the focus when a render has it, unless the focus is moved first.
    private string? _pendingFocusKey;

    private ConsoleLiveDisplayContext? _context;
    private CancellationTokenSource? _sessionCts;

    // Focus changes caused by a render, delivered in order once the render batch they come from is over.
    private Task _renderFocusChanges = Task.CompletedTask;

    /// <summary>
    /// Raised when the focused element changes.
    /// </summary>
    public event EventHandler<FocusChangedEventArgs>? FocusChanged;

    public FocusManager()
        : this(null)
    {
    }

    internal FocusManager(IFocusEventDispatcher? eventDispatcher)
    {
        _eventDispatcher = eventDispatcher;
    }

    /// <summary>
    /// Gets the key of the currently focused element.
    /// </summary>
    public string? CurrentFocusKey
    {
        get
        {
            lock (_sync)
            {
                return _focused?.Key;
            }
        }
    }

    /// <summary>
    /// Gets a value indicating whether the current render has focusable elements.
    /// </summary>
    public bool HasFocusables
    {
        get
        {
            lock (_sync)
            {
                return Targets_NoLock().Count > 0;
            }
        }
    }

    /// <summary>
    /// Returns the focus targets in focus order, with the focused one marked, from one consistent moment.
    /// </summary>
    internal FocusTargetInfo[] GetFocusTargets()
    {
        lock (_sync)
        {
            var targets = Targets_NoLock();
            var result = new FocusTargetInfo[targets.Count];
            for (var i = 0; i < result.Length; i++)
            {
                var target = targets[i];
                result[i] = new FocusTargetInfo(target.Key, target.VNodeId, target.VNodeId == _focused?.VNodeId);
            }

            return result;
        }
    }

    /// <summary>
    /// Determines whether the supplied focus key corresponds to the active focus target.
    /// </summary>
    /// <param name="key">Focus key to compare.</param>
    /// <returns><see langword="true"/> when the key matches the active focus target; otherwise <see langword="false"/>.</returns>
    public bool IsFocused(string? key)
        => key is not null && string.Equals(CurrentFocusKey, key, StringComparison.Ordinal);

    /// <summary>
    /// Attempts to retrieve the focused element of the current render.
    /// </summary>
    /// <param name="snapshot">Populated with focus target details when available.</param>
    /// <returns><see langword="true"/> when a focus target is active; otherwise <see langword="false"/>.</returns>
    internal bool TryGetFocusedTarget(out FocusTarget? snapshot)
    {
        lock (_sync)
        {
            snapshot = _focused;
            return snapshot is not null;
        }
    }

    /// <summary>
    /// Begins a new focus session on the provided live display context.
    /// </summary>
    /// <param name="context">Live display context associated with the current console render.</param>
    /// <param name="initialView">The initial view rendered to the console.</param>
    /// <param name="shutdownToken">Token that signals when the session should be cancelled.</param>
    /// <returns>A disposable scope that ends the session when disposed.</returns>
    internal FocusSession BeginSession(ConsoleLiveDisplayContext context, ConsoleViewResult initialView, CancellationToken shutdownToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(initialView);

        var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken);
        FocusTarget? initialFocus;

        lock (_sync)
        {
            // Components can focus an element, or ask for one not rendered yet, while mounting, before the session
            // starts; keep both.
            var pendingKey = _pendingFocusKey;
            var focused = _focused;

            ResetState_NoLock();
            _context = context;
            _sessionCts = linkedCts;
            _pendingFocusKey = pendingKey;
            _focused = focused;

            initialFocus = ApplyRender_NoLock(initialView.VdomRoot);
        }

        var initializationTask = initialFocus is not null
            ? TriggerFocusChangedAsync(null, initialFocus, linkedCts.Token)
            : Task.CompletedTask;

        return new FocusSession(this, context, linkedCts, initializationTask);
    }

    /// <summary>
    /// Moves focus to the next focusable target in traversal order.
    /// </summary>
    /// <param name="token">Cancellation token.</param>
    /// <returns><see langword="true"/> when focus changed; otherwise <see langword="false"/>.</returns>
    public Task<bool> FocusNextAsync(CancellationToken token = default)
        => MoveFocusAsync(+1, token);

    /// <summary>
    /// Moves focus to the previous focusable target in traversal order.
    /// </summary>
    /// <param name="token">Cancellation token.</param>
    /// <returns><see langword="true"/> when focus changed; otherwise <see langword="false"/>.</returns>
    public Task<bool> FocusPreviousAsync(CancellationToken token = default)
        => MoveFocusAsync(-1, token);

    private async Task<bool> MoveFocusAsync(int direction, CancellationToken token)
    {
        FocusTarget? previous;
        FocusTarget next;

        lock (_sync)
        {
            var targets = Targets_NoLock();
            if (targets.Count == 0)
            {
                return false;
            }

            // Explicit navigation wins over a request still waiting for its target to render.
            _pendingFocusKey = null;

            previous = _focused;
            var index = previous is null ? -1 : targets.FindIndex(t => t.VNodeId == previous.VNodeId);
            next = index < 0
                ? targets[direction > 0 ? 0 : targets.Count - 1]
                : targets[(index + direction + targets.Count) % targets.Count];
            _focused = next;
        }

        await TriggerFocusChangedAsync(previous, next, token).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Attempts to focus the target that matches the supplied key.
    /// If the target does not exist in the current render, the request is stored and applied
    /// when a later render contains it, unless focus is moved explicitly first.
    /// </summary>
    /// <param name="key">Focus key to activate.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>
    /// <see langword="true"/> when focus changes immediately; otherwise <see langword="false"/>.
    /// A <see langword="false"/> result can indicate the key was queued until its target renders.
    /// </returns>
    public async Task<bool> FocusAsync(string key, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new ArgumentException("Focus key cannot be null or whitespace.", nameof(key));
        }

        FocusTarget? previous;
        FocusTarget target;

        lock (_sync)
        {
            var found = FindByKey_NoLock(key);
            if (found is null)
            {
                _pendingFocusKey = key;
                return false;
            }

            _pendingFocusKey = null;
            if (found.VNodeId == _focused?.VNodeId)
            {
                return false;
            }

            previous = _focused;
            target = found;
            _focused = found;
        }

        await TriggerFocusChangedAsync(previous, target, token).ConfigureAwait(false);
        return true;
    }

    internal void EndSession(ConsoleLiveDisplayContext context)
    {
        lock (_sync)
        {
            if (ReferenceEquals(_context, context))
            {
                ResetState_NoLock();
            }
        }
    }

    /// <summary>
    /// Takes a render. The renderer calls this on its dispatcher, inside the render batch, so the focus always belongs
    /// to the render that events go to; the focus events a change causes are delivered after the batch.
    /// </summary>
    void IRenderTracker.OnRender(ConsoleRenderer.RenderSnapshot value)
    {
        lock (_sync)
        {
            var previous = _focused;
            var focused = ApplyRender_NoLock(value.Root);
            if (focused is not null)
            {
                QueueRenderFocusChange_NoLock(previous, focused, _sessionCts?.Token ?? CancellationToken.None);
            }
        }
    }

    /// <summary>
    /// Completes once the focus changes that renders so far caused have been delivered (<see cref="FocusChanged"/>
    /// raised and the focus events dispatched).
    /// </summary>
    internal Task WhenRenderFocusChangesDeliveredAsync()
    {
        lock (_sync)
        {
            return _renderFocusChanges;
        }
    }

    /// <summary>
    /// Makes <paramref name="root"/> the current render and finds the focus in it: the element a pending
    /// <see cref="FocusAsync"/> asked for, else the focused element when the render kept it, else the first target.
    /// </summary>
    /// <returns>The newly focused target, or <see langword="null"/> when the focus did not move to another element.</returns>
    private FocusTarget? ApplyRender_NoLock(VNode? root)
    {
        _root = root;
        _targets = null;
        var previous = _focused;

        if (_pendingFocusKey is { } pendingKey && FindByKey_NoLock(pendingKey) is { } requested)
        {
            _pendingFocusKey = null;
            _focused = requested;
        }
        else
        {
            // The same node, found again in this render: its key can change when it moved, its attributes and handlers too.
            _focused = previous is not null && FindFocusableById(root, previous.VNodeId) is { } kept
                ? kept
                : Targets_NoLock().FirstOrDefault();
        }

        return _focused is not null && _focused.VNodeId != previous?.VNodeId ? _focused : null;
    }

    private List<FocusTarget> Targets_NoLock()
        => _targets ??= _root is null ? [] : CollectTargets(_root);

    private FocusTarget? FindByKey_NoLock(string key)
        => Targets_NoLock().Find(t => string.Equals(t.Key, key, StringComparison.Ordinal));

    private void ResetState_NoLock()
    {
        _context = null;
        _sessionCts = null;
        _root = null;
        _targets = null;
        _focused = null;
        _pendingFocusKey = null;
    }

    // Raising FocusChanged or dispatching focus events inside the render batch would run handlers in the middle of it
    // (a nested batch), so they run on the thread pool after it, one change after the other in render order.
    private void QueueRenderFocusChange_NoLock(FocusTarget? previousTarget, FocusTarget target, CancellationToken token)
    {
        _renderFocusChanges = _renderFocusChanges.ContinueWith(
            _ => DeliverRenderFocusChangeAsync(previousTarget, target, token),
            CancellationToken.None,
            TaskContinuationOptions.DenyChildAttach,
            TaskScheduler.Default).Unwrap();
    }

    private async Task DeliverRenderFocusChangeAsync(FocusTarget? previousTarget, FocusTarget target, CancellationToken token)
    {
        try
        {
            await TriggerFocusChangedAsync(previousTarget, target, token).ConfigureAwait(false);
        }
        catch
        {
            // Nobody awaits a change a render caused: a session that ended, a renderer that is gone or a failing
            // FocusChanged handler must not stop the changes after it.
        }
    }

    private async Task TriggerFocusChangedAsync(FocusTarget? previousTarget, FocusTarget target, CancellationToken token)
    {
        if (token.IsCancellationRequested)
        {
            return;
        }

        FocusChanged?.Invoke(this, new FocusChangedEventArgs(target.Key));

        if (_eventDispatcher is not { } dispatcher)
        {
            return;
        }

        token.ThrowIfCancellationRequested();

        if (previousTarget is not null)
        {
            await DispatchFocusEventAsync(dispatcher, previousTarget, "onfocusout", "focusout", focused: false, token).ConfigureAwait(false);
        }

        await DispatchFocusEventAsync(dispatcher, target, "onfocusin", "focusin", focused: true, token).ConfigureAwait(false);
        await DispatchFocusEventAsync(dispatcher, target, "onfocus", "focus", focused: true, token).ConfigureAwait(false);
    }

    // Goes to the node in the render current when the event is dispatched. A node that is gone is skipped, and so is an
    // event that the focus has since overtaken: a late "focus" would mark an element focused after the focus moved on.
    private Task DispatchFocusEventAsync(IFocusEventDispatcher dispatcher, FocusTarget target, string eventName, string eventType, bool focused, CancellationToken token)
        => dispatcher.DispatchAsync(
            root => IsFocusedNode(target) == focused ? FindHandlerId(root, target, eventName) : null,
            new FocusEventArgs { Type = eventType },
            token);

    private bool IsFocusedNode(FocusTarget target)
    {
        lock (_sync)
        {
            return _focused?.VNodeId == target.VNodeId;
        }
    }

    /// <summary>
    /// Finds <paramref name="target"/>'s handler for <paramref name="eventName"/> in a render rooted at
    /// <paramref name="root"/>, matching the target by its node identity.
    /// </summary>
    /// <returns><see langword="null"/> when that render does not have the node, or the node has no such handler.</returns>
    internal static ulong? FindHandlerId(VNode? root, FocusTarget target, string eventName)
        => FindNode(root, target.VNodeId) is { } node && node.Events.TryGetEvent(eventName, out var nodeEvent)
            ? nodeEvent.HandlerId
            : null;

    private static VNode? FindNode(VNode? node, string id)
    {
        if (node is null)
        {
            return null;
        }

        if (node.Kind == VNodeKind.Element && node.ID == id)
        {
            return node;
        }

        foreach (var child in node.Children)
        {
            if (FindNode(child, id) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    // Walks the tree without collecting every target: this runs in every render batch.
    private static FocusTarget? FindFocusableById(VNode? root, string id)
    {
        if (root is null)
        {
            return null;
        }

        var path = new List<int> { 0 };
        return Find(root, path);

        FocusTarget? Find(VNode node, List<int> path)
        {
            if (node.Kind == VNodeKind.Element && node.ID == id)
            {
                return IsFocusable(node) ? new FocusTarget(node, [.. path]) : null;
            }

            var children = node.Children;
            for (var i = 0; i < children.Count; i++)
            {
                path.Add(i);
                var found = Find(children[i], path);
                path.RemoveAt(path.Count - 1);
                if (found is not null)
                {
                    return found;
                }
            }

            return null;
        }
    }

    private static List<FocusTarget> CollectTargets(VNode root)
    {
        var targets = new List<FocusTarget>();
        CollectRecursive(root, [0], targets);

        // Without any focus order, DOM order stands and there is nothing to sort.
        if (!targets.Exists(static target => target.Attributes.ContainsKey("data-focus-order")))
        {
            return targets;
        }

        // Elements with a focus order come first, by that order; DOM order breaks ties and orders the rest.
        return targets
            .Select(static (target, index) => new
            {
                Target = target,
                OriginalIndex = index,
                FocusOrder = target.Attributes.TryGetValue("data-focus-order", out var orderStr) && int.TryParse(orderStr, out var order)
                    ? order
                    : int.MaxValue,
            })
            .OrderBy(static item => item.FocusOrder)
            .ThenBy(static item => item.OriginalIndex)
            .Select(static item => item.Target)
            .ToList();
    }

    private static void CollectRecursive(VNode node, List<int> path, List<FocusTarget> targets)
    {
        if (node.Kind == VNodeKind.Element && IsFocusable(node))
        {
            targets.Add(new FocusTarget(node, [.. path]));
        }

        var children = node.Children;
        for (var i = 0; i < children.Count; i++)
        {
            path.Add(i);
            CollectRecursive(children[i], path, targets);
            path.RemoveAt(path.Count - 1);
        }
    }

    private static bool IsFocusable(VNode element)
    {
        if (element.Kind != VNodeKind.Element)
        {
            return false;
        }

        if (element.Attributes.TryGetValue("data-focusable", out var focusableValue)
            && !string.IsNullOrWhiteSpace(focusableValue)
            && bool.TryParse(focusableValue, out var focusable))
        {
            return focusable;
        }

        return element.Events.Count > 0;
    }

    /// <summary>This method does nothing. The focus manager no longer observes the renderer; it tracks it.</summary>
    [Obsolete("FocusManager is no longer a render snapshot observer. This method does nothing.")]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public void OnCompleted()
    {
    }

    /// <summary>This method does nothing. The focus manager no longer observes the renderer; it tracks it.</summary>
    [Obsolete("FocusManager is no longer a render snapshot observer. This method does nothing.")]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public void OnError(Exception error)
    {
    }

    internal readonly record struct FocusTargetInfo(string Key, string VNodeId, bool IsFocused);

    /// <summary>
    /// A focusable element of one render: its node, and the key it is known by (its <c>@key</c>, else its path).
    /// </summary>
    internal sealed class FocusTarget
    {
        private readonly VNode _vnode;

        public FocusTarget(VNode vnode, int[] path)
        {
            _vnode = vnode;
            Key = vnode.Key ?? string.Join('.', path);
        }

        public string Key { get; }

        /// <summary>Gets the node's identity, which stays the same in every render that keeps the element.</summary>
        public string VNodeId => _vnode.ID;

        public IReadOnlyDictionary<string, string?> Attributes => _vnode.Attributes;

        public IReadOnlyCollection<VNodeEvent> Events => _vnode.Events;
    }

    /// <summary>
    /// Disposable scope representing an active focus session.
    /// </summary>
    internal sealed class FocusSession : IDisposable
    {
        private readonly FocusManager _manager;
        private readonly ConsoleLiveDisplayContext _context;
        private readonly CancellationTokenSource _cts;
        private bool _disposed;

        internal FocusSession(FocusManager manager, ConsoleLiveDisplayContext context, CancellationTokenSource cts, Task initializationTask)
        {
            _manager = manager;
            _context = context;
            _cts = cts;
            InitializationTask = initializationTask ?? Task.CompletedTask;
        }

        /// <summary>
        /// Gets a token that is cancelled when the session ends.
        /// </summary>
        public CancellationToken Token => _cts.Token;

        /// <summary>
        /// Gets a task that completes once the initial focus state has been propagated.
        /// </summary>
        public Task InitializationTask { get; }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                _cts.Cancel();
            }
            catch
            {
                // Ignore cancellation exceptions during teardown.
            }
            finally
            {
                _cts.Dispose();
                _manager.EndSession(_context);
            }
        }
    }
}

/// <summary>
/// Event arguments emitted when focus switches between targets.
/// </summary>
public sealed class FocusChangedEventArgs : EventArgs
{
    internal FocusChangedEventArgs(string key)
    {
        Key = key;
    }

    /// <summary>
    /// Gets the focus key associated with the active target.
    /// </summary>
    public string Key { get; }
}
