// Copyright (c) RazorConsole. All rights reserved.

using System.Text;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RazorConsole.Core.Extensions;
using RazorConsole.Core.Focus;
using RazorConsole.Core.Rendering;
using RazorConsole.Core.Vdom;

namespace RazorConsole.Core.Input;

internal sealed class TerminalKeyboardEventArgs : KeyboardEventArgs
{
    public bool Handled { get; set; }
}

internal sealed class KeyboardEventManager
{
    private readonly FocusManager _focusManager;
    private readonly IRenderEventDispatcher _dispatcher;
    private readonly ILogger<KeyboardEventManager> _logger;
    // The text of the focused element, by node identity: it keeps its text when a render moves the element, and starts
    // again from the element's value once the focus moves away or the app gives the element another value.
    private TextBuffer? _buffer;
    private readonly ScrollInputNavigator? _scroll;

    public KeyboardEventManager(
        FocusManager focusManager,
        IRenderEventDispatcher dispatcher,
        ILogger<KeyboardEventManager>? logger = null,
        ScrollInputNavigator? scroll = null)
    {
        _scroll = scroll;
        _focusManager = focusManager;
        _dispatcher = dispatcher;
        _logger = logger ?? NullLogger<KeyboardEventManager>.Instance;

        // Only drops a buffer the focus left: the input loop may already have started the next element's.
        _focusManager.FocusChanged += (_, _) =>
        {
            if (Volatile.Read(ref _buffer) is { } buffer && !_focusManager.IsFocusedNode(buffer.NodeId))
            {
                Interlocked.CompareExchange(ref _buffer, null, buffer);
            }
        };
    }

    internal async Task HandleKeyAsync(ConsoleKeyInfo keyInfo, CancellationToken token)
    {
        if (_focusManager.FocusedNode is not { } initialTarget)
        {
            return;
        }

        // The handler may rerender this node and change its input attributes
        // (for example, Tab completion closes a menu). Capture ownership before
        // dispatch so the same key cannot also trigger default focus traversal.
        var managedKey = (keyInfo.Key != ConsoleKey.Tab || initialTarget.Attributes.GetValueOrDefault("data-manage-tab") == "true")
            && initialTarget.Attributes.TryGetValue("data-input-managed", out var managed) && managed == "true";
        // Text entry stays: only focus traversal and activation are the terminal's defaults to prevent.
        // Razor compiles @onkeydown:preventDefault to an attribute; it applies from the element or an ancestor.
        var preventDefault = keyInfo.Key is ConsoleKey.Tab or ConsoleKey.Enter
            && _focusManager.FocusedPath.Any(node => MouseEventManager.HasFlag(node, "preventDefault", "onkeydown"));
        var handled = await DispatchKeyboardEventAsync(initialTarget, "onkeydown", keyInfo, token).ConfigureAwait(false);

        if (managedKey || handled || preventDefault)
        {
            await DispatchKeyboardEventAsync(initialTarget, "onkeyup", keyInfo, token).ConfigureAwait(false);
            return;
        }

        // Keys nobody handled scroll the nearest scroll container of the focused element.
        if (_scroll is not null && await _scroll.TryScrollAsync(initialTarget.ID, keyInfo.Key).ConfigureAwait(false))
        {
            await DispatchKeyboardEventAsync(initialTarget, "onkeyup", keyInfo, token).ConfigureAwait(false);
            return;
        }

        switch (keyInfo.Key)
        {
            case ConsoleKey.Tab:
                await HandleTabAsync(keyInfo, token).ConfigureAwait(false);
                break;
            case ConsoleKey.Enter:
                await TriggerActivationAsync(initialTarget, token).ConfigureAwait(false);
                break;
            default:
                if (ShouldRaiseKeyPress(keyInfo))
                {
                    await DispatchKeyboardEventAsync(initialTarget, "onkeypress", keyInfo, token).ConfigureAwait(false);
                }

                await HandleTextInputAsync(initialTarget, keyInfo, token).ConfigureAwait(false);
                break;
        }

        await DispatchKeyboardEventAsync(initialTarget, "onkeyup", keyInfo, token).ConfigureAwait(false);
    }

    private async Task HandleTabAsync(ConsoleKeyInfo keyInfo, CancellationToken token)
    {
        try
        {
            if ((keyInfo.Modifiers & ConsoleModifiers.Shift) != 0)
            {
                await _focusManager.FocusPreviousAsync(token).ConfigureAwait(false);
            }
            else
            {
                await _focusManager.FocusNextAsync(token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogUnableToUpdateFocusTarget(ex);
        }
    }

    private async Task HandleTextInputAsync(VNode keyTarget, ConsoleKeyInfo keyInfo, CancellationToken token)
    {
        // A keydown handler that focused an input (opening a dialog) must not type its key into it.
        if (_focusManager.FocusedNode is not { } target || target.ID != keyTarget.ID)
        {
            return;
        }

        if (ApplyKeyToBuffer(target, keyInfo))
        {
            await DispatchInputAsync(target, token).ConfigureAwait(false);
        }
    }

    private async Task DispatchInputAsync(VNode target, CancellationToken token)
    {
        if (target.Events.TryGetEvent("oninput", out var inputEvent))
        {
            var value = GetBuffer(target).BeginDispatch();
            await DispatchAsync(target, inputEvent, new ChangeEventArgs { Value = value }, token).ConfigureAwait(false);
        }
    }

    private async Task TriggerActivationAsync(VNode keyTarget, CancellationToken token)
    {
        // Activate only the element that received the key. When its keydown handler moved focus (for
        // example by navigating), the newly focused element must not be clicked by the same Enter.
        if (_focusManager.FocusedNode is not { } target || target.ID != keyTarget.ID)
        {
            return;
        }

        var value = GetBuffer(target).Text.ToString();

        if (target.Events.TryGetEvent("onclick", out var clickEvent))
        {
            var clickArgs = new MouseEventArgs
            {
                Type = "click",
                Detail = 1,
                Button = 0,
            };

            await DispatchAsync(target, clickEvent, clickArgs, token).ConfigureAwait(false);
        }

        if (target.Events.TryGetEvent("onchange", out var changeEvent))
        {
            var changeArgs = new ChangeEventArgs { Value = value };
            await DispatchAsync(target, changeEvent, changeArgs, token).ConfigureAwait(false);
        }
    }

    // A render can replace the target's handler ids between reading the focused target and dispatching: the id is
    // taken from the target's current render, on the dispatcher.
    private async Task DispatchAsync(VNode target, VNodeEvent @event, EventArgs args, CancellationToken token)
    {
        try
        {
            await _dispatcher.DispatchAsync(root => FocusManager.FindHandlerId(root, target.ID, @event.Name), args, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogFailedToDispatchHandler(ex, @event.Name);
        }
    }

    private async Task<bool> DispatchKeyboardEventAsync(VNode target, string eventName, ConsoleKeyInfo keyInfo, CancellationToken token)
    {
        if (!target.Events.TryGetEvent(eventName, out var nodeEvent))
        {
            return false;
        }

        var args = CreateKeyboardEventArgs(keyInfo, eventName);
        await DispatchAsync(target, nodeEvent, args, token).ConfigureAwait(false);
        return args.Handled;
    }

    private bool ApplyKeyToBuffer(VNode target, ConsoleKeyInfo keyInfo)
    {
        var buffer = GetBuffer(target).Text;
        if (keyInfo.Key == ConsoleKey.Backspace)
        {
            if (buffer.Length == 0)
            {
                return false;
            }

            buffer.Length--;
            return true;
        }

        if (char.IsControl(keyInfo.KeyChar))
        {
            return false;
        }

        buffer.Append(keyInfo.KeyChar);
        return true;
    }

    private TextBuffer GetBuffer(VNode target)
    {
        var value = target.Attributes.GetValueOrDefault("value") ?? string.Empty;
        if (Volatile.Read(ref _buffer) is not { } buffer || buffer.NodeId != target.ID)
        {
            buffer = new TextBuffer(target.ID, value);
            Volatile.Write(ref _buffer, buffer);
        }
        else
        {
            buffer.Follow(value);
        }

        return buffer;
    }

    private sealed class TextBuffer(string nodeId, string value)
    {
        // An element that never renders what is typed would keep every text.
        private const int MaxUnrendered = 256;

        // Texts sent to the app that the element has not rendered yet, oldest first.
        private readonly List<string> _unrendered = [];
        private string _rendered = value;

        public string NodeId { get; } = nodeId;

        public StringBuilder Text { get; } = new(value);

        public string BeginDispatch()
        {
            var text = Text.ToString();
            if (_unrendered.Count == MaxUnrendered)
            {
                _unrendered.RemoveAt(0);
            }

            _unrendered.Add(text);
            return text;
        }

        // Renders lag behind the keys, so a new value can be the text of an earlier key: the keys typed since then stay.
        // Any other value is the app's own, such as the empty text after a submit, and replaces what was typed.
        public void Follow(string rendered)
        {
            if (Text.Equals(rendered.AsSpan()))
            {
                _rendered = rendered;
                _unrendered.Clear();
                return;
            }

            if (string.Equals(rendered, _rendered, StringComparison.Ordinal))
            {
                return;
            }

            _rendered = rendered;
            var echo = _unrendered.IndexOf(rendered);
            if (echo >= 0)
            {
                _unrendered.RemoveRange(0, echo + 1);
                return;
            }

            _unrendered.Clear();
            Text.Clear().Append(rendered);
        }
    }

    private static TerminalKeyboardEventArgs CreateKeyboardEventArgs(ConsoleKeyInfo keyInfo, string eventName)
    {
        var type = eventName.StartsWith("on", StringComparison.OrdinalIgnoreCase)
            ? eventName[2..]
            : eventName;

        type = type.ToLowerInvariant();

        return new TerminalKeyboardEventArgs
        {
            Type = type,
            Key = ResolveKeyValue(keyInfo),
            Code = ResolveKeyCode(keyInfo),
            Location = 0,
            Repeat = false,
            AltKey = (keyInfo.Modifiers & ConsoleModifiers.Alt) != 0,
            CtrlKey = (keyInfo.Modifiers & ConsoleModifiers.Control) != 0,
            MetaKey = false,
            ShiftKey = (keyInfo.Modifiers & ConsoleModifiers.Shift) != 0,
        };
    }

    private static string ResolveKeyValue(ConsoleKeyInfo keyInfo)
    {
        if (!char.IsControl(keyInfo.KeyChar) && keyInfo.KeyChar != '\0')
        {
            return keyInfo.KeyChar.ToString();
        }

        return keyInfo.Key switch
        {
            ConsoleKey.Enter => "Enter",
            ConsoleKey.Tab => "Tab",
            ConsoleKey.Backspace => "Backspace",
            ConsoleKey.Escape => "Escape",
            ConsoleKey.UpArrow => "ArrowUp",
            ConsoleKey.DownArrow => "ArrowDown",
            ConsoleKey.LeftArrow => "ArrowLeft",
            ConsoleKey.RightArrow => "ArrowRight",
            _ => keyInfo.Key.ToString(),
        };
    }

    private static string ResolveKeyCode(ConsoleKeyInfo keyInfo)
    {
        if (keyInfo.Key >= ConsoleKey.A && keyInfo.Key <= ConsoleKey.Z)
        {
            return $"Key{keyInfo.Key}";
        }

        if (keyInfo.Key >= ConsoleKey.D0 && keyInfo.Key <= ConsoleKey.D9)
        {
            var digit = (int)keyInfo.Key - (int)ConsoleKey.D0;
            return $"Digit{digit}";
        }

        return keyInfo.Key.ToString();
    }

    private static bool ShouldRaiseKeyPress(ConsoleKeyInfo keyInfo)
    {
        return !char.IsControl(keyInfo.KeyChar) && keyInfo.KeyChar != '\0';
    }

    internal static bool ShouldBatchInput(ConsoleKeyInfo keyInfo) => TerminalInputEvents.IsBatchable(keyInfo);

    internal bool IsManagedFocus()
        => _focusManager.FocusedNode is { } target
            && target.Attributes.TryGetValue("data-input-managed", out var managed) && managed == "true";

    /// <summary>
    /// Handles keys that arrived together (see <see cref="KeyBatchInputEvent"/>), the way the console input loop always
    /// has: unless the focused element manages its input, a run of printable keys and Backspace is applied as one
    /// <c>oninput</c>, a key that is neither ends the run and is handled as a key press, and the keys after it are
    /// handled the same way. A run of one key is a key press.
    /// </summary>
    internal async Task HandleKeyBatchAsync(IReadOnlyList<ConsoleKeyInfo> keys, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var index = 0;
        while (index < keys.Count)
        {
            var key = keys[index++];
            if (ShouldBatchInput(key) && index < keys.Count && !IsManagedFocus())
            {
                index = await HandleTextRunAsync(key, keys, index, token).ConfigureAwait(false);
            }
            else
            {
                await HandleKeyAsync(key, token).ConfigureAwait(false);
            }
        }
    }

    // Applies firstKey and the printable keys after it as one oninput. Returns the index of the first key not handled.
    private async Task<int> HandleTextRunAsync(ConsoleKeyInfo firstKey, IReadOnlyList<ConsoleKeyInfo> keys, int index, CancellationToken token)
    {
        if (_focusManager.FocusedNode is not { } target)
        {
            return index;
        }

        // Apply each key to the buffer (intermediate values are discarded; the final value is dispatched).
        ApplyKeyToBuffer(target, firstKey);
        var batchCount = 1;
        while (index < keys.Count && batchCount < TerminalInputEvents.MaxBatchSize)
        {
            var nextKey = keys[index++];

            // A special key (Enter, Tab, etc.) ends the run: dispatch the text so far, then handle the key normally.
            if (!ShouldBatchInput(nextKey))
            {
                await DispatchInputAsync(target, token).ConfigureAwait(false);
                await HandleKeyAsync(nextKey, token).ConfigureAwait(false);
                return index;
            }

            ApplyKeyToBuffer(target, nextKey);
            batchCount++;
        }

        // Dispatch a single oninput event with the final accumulated value
        await DispatchInputAsync(target, token).ConfigureAwait(false);
        return index;
    }
}
