// Copyright (c) RazorConsole. All rights reserved.

using System.ComponentModel;
using Microsoft.AspNetCore.Components.Web;
using RazorConsole.Core.Input;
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
/// in the work item that records it, so it always has the render that events are dispatched to. Tracking starts with
/// the current render, whose first focusable element takes the focus unless a <see cref="FocusAsync"/> asked for
/// another one first. When a render removes the focused element, the focus moves to the first focusable element of that
/// render.
/// </para>
/// </remarks>
public sealed class FocusManager : IRenderTracker
{
    private readonly IRenderEventDispatcher? _eventDispatcher;
    private readonly Lock _sync = new();

    // The tree of the latest render, and its focus targets in focus order, worked out the first time they are needed.
    private VNode? _root;
    private List<VNode>? _targets;

    // A node of _root, or null when nothing has the focus.
    private VNode? _focused;

    // A FocusAsync key whose element has not rendered yet: it gets the focus when a render has it, unless the focus is moved first.
    private string? _pendingFocusKey;

    // Focus changes caused by a render, delivered in order once the render batch they come from is over.
    private Task _renderFocusChanges = Task.CompletedTask;

    /// <summary>
    /// Raised when the focused element changes.
    /// </summary>
    /// <remarks>
    /// In an app, handlers run on the renderer's dispatcher, where component code runs, never inside a render batch:
    /// a component can update its state and call <c>StateHasChanged</c> directly. Changes are reported in the order
    /// they happen, before the <c>focusout</c>, <c>focusin</c> and <c>focus</c> events they cause. A change that the
    /// focus has moved past by the time it would be reported is skipped, so the last one raised names the focused element.
    /// </remarks>
    public event EventHandler<FocusChangedEventArgs>? FocusChanged;

    public FocusManager()
        : this(null)
    {
    }

    internal FocusManager(IRenderEventDispatcher? eventDispatcher)
    {
        _eventDispatcher = eventDispatcher;
    }

    /// <summary>
    /// Gets the key of the currently focused element.
    /// </summary>
    public string? CurrentFocusKey => FocusedNode is { } focused ? KeyOf(focused) : null;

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

    /// <summary>Gets the focused node of the current render, or <see langword="null"/> when nothing has the focus.</summary>
    internal VNode? FocusedNode
    {
        get
        {
            lock (_sync)
            {
                return _focused;
            }
        }
    }

    /// <summary>Gets the focused node and its ancestors, root first; empty when nothing has the focus.</summary>
    internal IReadOnlyList<VNode> FocusedPath
    {
        get
        {
            lock (_sync)
            {
                if (_root is not { } root || _focused is not { } focused)
                {
                    return [];
                }

                return MouseEventManager.Path(root, focused.ID);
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
            return [.. Targets_NoLock().Select(t => new FocusTargetInfo(KeyOf(t), t.ID, t.ID == _focused?.ID))];
        }
    }

    /// <summary>
    /// Determines whether the supplied focus key corresponds to the active focus target.
    /// </summary>
    /// <param name="key">Focus key to compare.</param>
    /// <returns><see langword="true"/> when the key matches the active focus target; otherwise <see langword="false"/>.</returns>
    public bool IsFocused(string? key)
        => key is not null && string.Equals(CurrentFocusKey, key, StringComparison.Ordinal);

    internal bool IsFocusedNode(string nodeId)
        => FocusedNode?.ID == nodeId;

    /// <summary>
    /// Gets the focus key of <paramref name="node"/>: its <c>@key</c>, else its node identity. Either way it stays the
    /// same in every render that keeps the element, wherever it moves.
    /// </summary>
    internal static string KeyOf(VNode node)
        => node.Key ?? node.ID;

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
        VNode? previous;
        VNode next;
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
            var index = previous is null ? -1 : targets.FindIndex(t => t.ID == previous.ID);
            next = index < 0 ? targets[direction > 0 ? 0 : ^1] : targets[(index + direction + targets.Count) % targets.Count];
            _focused = next;
        }

        await ChangeFocusAsync(previous, next, token).ConfigureAwait(false);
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

        VNode? previous;
        VNode? target;
        lock (_sync)
        {
            target = FindByKey_NoLock(key);
            _pendingFocusKey = target is null ? key : null;
            if (target is null || target.ID == _focused?.ID)
            {
                return false;
            }

            previous = _focused;
            _focused = target;
        }

        await ChangeFocusAsync(previous, target, token).ConfigureAwait(false);
        return true;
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
            _root = value.Root;
            _targets = null;

            // The element a pending FocusAsync asked for, else the same node found again in this render (its key,
            // attributes and handlers can have changed), else the first target.
            if (_pendingFocusKey is { } pendingKey && FindByKey_NoLock(pendingKey) is { } requested)
            {
                _pendingFocusKey = null;
                _focused = requested;
            }
            else
            {
                _focused = previous is not null && FindNode(_root, previous.ID) is { } kept && IsFocusable(kept)
                    ? kept
                    : Targets_NoLock().FirstOrDefault();
            }

            if (_focused is { } focused && focused.ID != previous?.ID)
            {
                _renderFocusChanges = DeliverRenderFocusChangeAsync(_renderFocusChanges, previous, focused);
            }
        }
    }

    /// <summary>
    /// Completes once the focus changes that renders so far caused have been delivered (<see cref="FocusChanged"/>
    /// raised and the focus events dispatched). Hosts wait for it after tracking starts, so input begins with the
    /// first element's focus events already run.
    /// </summary>
    internal Task WhenRenderFocusChangesDeliveredAsync()
    {
        lock (_sync)
        {
            return _renderFocusChanges;
        }
    }

    // Raising FocusChanged or dispatching focus events inside the render batch would run handlers in the middle of it
    // (a nested batch), so they are delivered off the dispatcher after it, one change after the other in render order.
    // Nobody awaits them: a renderer that is gone or a failing handler must not stop the changes after it.
    private async Task DeliverRenderFocusChangeAsync(Task earlierChanges, VNode? previous, VNode target)
    {
        await earlierChanges.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        try
        {
            await ChangeFocusAsync(previous, target, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private async Task ChangeFocusAsync(VNode? previous, VNode target, CancellationToken token)
    {
        if (token.IsCancellationRequested)
        {
            return;
        }

        if (_eventDispatcher is not { } dispatcher)
        {
            // No renderer to run component code on: report the change where it happened.
            FocusChanged?.Invoke(this, new FocusChangedEventArgs(KeyOf(target)));
            return;
        }

        await dispatcher.InvokeAsync(() =>
        {
            if (IsFocusedNode(target.ID))
            {
                FocusChanged?.Invoke(this, new FocusChangedEventArgs(KeyOf(target)));
            }
        }).ConfigureAwait(false);

        token.ThrowIfCancellationRequested();
        if (previous is not null)
        {
            await DispatchFocusEventAsync(dispatcher, previous, "focusout", focused: false, token).ConfigureAwait(false);
        }

        await DispatchFocusEventAsync(dispatcher, target, "focusin", focused: true, token).ConfigureAwait(false);
        await DispatchFocusEventAsync(dispatcher, target, "focus", focused: true, token).ConfigureAwait(false);
    }

    // Goes to the node in the render current when the event is dispatched. A node that is gone is skipped, and so is an
    // event that the focus has since overtaken: a late "focus" would mark an element focused after the focus moved on.
    private Task DispatchFocusEventAsync(IRenderEventDispatcher dispatcher, VNode target, string type, bool focused, CancellationToken token)
        => dispatcher.DispatchAsync(
            root => IsFocusedNode(target.ID) == focused ? FindHandlerId(root, target.ID, "on" + type) : null,
            new FocusEventArgs { Type = type },
            token);

    private List<VNode> Targets_NoLock()
        => _targets ??= CollectTargets(_root);

    private VNode? FindByKey_NoLock(string key)
        => Targets_NoLock().Find(t => string.Equals(KeyOf(t), key, StringComparison.Ordinal));

    /// <summary>
    /// Finds the handler for <paramref name="eventName"/> of the node with identity <paramref name="nodeId"/> in a
    /// render rooted at <paramref name="root"/>.
    /// </summary>
    /// <returns><see langword="null"/> when that render does not have the node, or the node has no such handler.</returns>
    internal static ulong? FindHandlerId(VNode? root, string nodeId, string eventName)
        => FindNode(root, nodeId) is { } node && node.Events.TryGetEvent(eventName, out var nodeEvent)
            ? nodeEvent.HandlerId
            : null;

    // Walks the tree without collecting every target: this runs in every render batch.
    private static VNode? FindNode(VNode? node, string id)
    {
        if (node is null || (node.Kind == VNodeKind.Element && node.ID == id))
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

    private static List<VNode> CollectTargets(VNode? root)
    {
        var targets = new List<VNode>();
        Collect(root);

        // Elements with a focus order come first, by that order; DOM order (OrderBy is stable) breaks ties and orders
        // the rest. Without any focus order there is nothing to sort.
        return targets.Exists(static t => t.Attributes.ContainsKey("data-focus-order"))
            ? [.. targets.OrderBy(FocusOrder)]
            : targets;

        void Collect(VNode? node)
        {
            if (node is null)
            {
                return;
            }

            // Retained snapshots share unchanged subtrees between renders, so a subtree without targets is walked once.
            if (node.Slot is not null && !HasFocusTargets(node))
            {
                return;
            }

            if (IsFocusable(node))
            {
                targets.Add(node);
            }

            foreach (var child in node.Children)
            {
                Collect(child);
            }
        }
    }

    private static bool HasFocusTargets(VNode node)
    {
        if (node.HasFocusTargets is { } known)
        {
            return known;
        }

        var found = IsFocusable(node);
        var children = node.Children;
        for (var i = 0; !found && i < children.Count; i++)
        {
            found = HasFocusTargets(children[i]);
        }

        node.HasFocusTargets = found;
        return found;
    }

    private static int FocusOrder(VNode node)
        => node.Attributes.TryGetValue("data-focus-order", out var value) && int.TryParse(value, out var order) ? order : int.MaxValue;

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
