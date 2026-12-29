// Copyright (c) RazorConsole. All rights reserved.

#nullable enable
#pragma warning disable BL0006 // RenderTree types are "internal-ish"; acceptable for console renderer.
using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.Extensions.Logging;
using RazorConsole.Core.Extensions;
using RazorConsole.Core.Layout;
using RazorConsole.Core.Rendering.ComponentMarkup;
using RazorConsole.Core.Vdom;

namespace RazorConsole.Core.Rendering;

internal sealed class ConsoleRenderer(
    IServiceProvider services,
    ILoggerFactory loggerFactory,
    WidgetTranslationContext? widgetTranslationContext = null,
    LayoutEngine? layoutEngine = null,
    VNodeIdAccessor? vnodeIdAccessor = null,
    VNodeLayoutAccessor? vnodeLayoutAccessor = null,
    TerminalMonitor? terminalMonitor = null,
    ScrollStateRegistry? scrollStateRegistry = null)
    : Renderer(services, loggerFactory),
    IObservable<ConsoleRenderer.RenderSnapshot>
{
    private readonly Dictionary<int, VNode> _componentRoots = [];
    private readonly Stack<VNode> _cursor = new();
    private readonly Dispatcher _dispatcher = Dispatcher.CreateDefault();
    private readonly ILogger<ConsoleRenderer> _logger = loggerFactory?.CreateLogger<ConsoleRenderer>()
        ?? throw new ArgumentNullException(nameof(loggerFactory));
    private readonly FrameLayouter _layouter = new(
        widgetTranslationContext ?? new WidgetTranslationContext(),
        layoutEngine ?? new LayoutEngine(),
        terminalMonitor,
        scrollStateRegistry,
        vnodeLayoutAccessor);
    private readonly VNodeIdAccessor? _vnodeIdAccessor = vnodeIdAccessor;
    private readonly VNodeLayoutAccessor? _vnodeLayoutAccessor = vnodeLayoutAccessor;
    private readonly Lock _observersSync = new();
    private readonly List<IObserver<RenderSnapshot>> _observers = [];
    private readonly Lock _observerNotificationSync = new();
    private ImmutableArray<IRenderTracker> _trackers = [];

    private TaskCompletionSource<RenderSnapshot>? _pendingRender;
    private RenderSnapshot? _pendingObserverSnapshot;
    private int _rootComponentId = -1;
    private bool _observerNotificationScheduled;
    private RenderSnapshot _lastSnapshot = RenderSnapshot.Empty;
    private long _snapshotSequence;
    private long _treeVersion;
    private long? _snapshotTreeVersion;
    private bool _snapshotFailed;
    private bool _disposed;

    public override Dispatcher Dispatcher => _dispatcher;

    private VNode? _wrapper;

#if NET9_0_OR_GREATER
    /// <summary>The console renderer is interactive: components handle events as soon as they render.</summary>
    protected override RendererInfo RendererInfo { get; } = new("Console", isInteractive: true);
#endif

    /// <summary>Gets the engine-owned scroll state, or <see langword="null"/> when the host did not register one.</summary>
    internal ScrollStateRegistry? ScrollRegistry => scrollStateRegistry;

    /// <summary>Lays out the trees this renderer's snapshots carry, when they are painted.</summary>
    internal FrameLayouter Layouter => _layouter;

    /// <summary>
    /// Forgets the cached snapshot, so the next refresh builds a new one that no observer is told about, as after a
    /// snapshot that failed to build.
    /// </summary>
    internal void InvalidateSnapshot()
        => Dispatcher.InvokeAsync(() => _snapshotTreeVersion = null).GetAwaiter().GetResult();

    /// <summary>
    /// Returns the current snapshot, built on the dispatcher. Off the dispatcher this blocks the calling thread until the
    /// dispatcher is free, and the dispatcher runs its work on the thread pool: callers on thread pool threads that block
    /// here at the same time can leave it no thread to run on. Code that can await uses <see cref="RefreshSnapshotAsync"/>.
    /// </summary>
    internal RenderSnapshot RefreshSnapshot()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // Not stored here: building a snapshot already records it on the dispatcher, and writing the result back from this
        // thread could replace a newer snapshot that a render published in the meantime.
        return Dispatcher.CheckAccess()
            ? GetCurrentSnapshot()
            : Dispatcher.InvokeAsync(GetCurrentSnapshot).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Returns the current snapshot, built on the dispatcher, without blocking the calling thread while the dispatcher is busy.
    /// </summary>
    internal Task<RenderSnapshot> RefreshSnapshotAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Dispatcher.CheckAccess()
            ? Task.FromResult(GetCurrentSnapshot())
            : Dispatcher.InvokeAsync(GetCurrentSnapshot);
    }

    /// <summary>
    /// Returns the last snapshot while the VDOM has not changed since; otherwise builds a new one. A snapshot only holds
    /// the tree: its source lays the tree out when it is painted, for the terminal size and scroll state of that moment.
    /// </summary>
    private RenderSnapshot GetCurrentSnapshot()
        => _snapshotTreeVersion == _treeVersion
            ? _lastSnapshot
            : CreateSnapshot();

    public Task<RenderSnapshot> MountComponentAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TComponent>(ParameterView parameters, CancellationToken cancellationToken)
        where TComponent : IComponent
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        cancellationToken.ThrowIfCancellationRequested();

        TComponent component = (TComponent)InstantiateComponent(typeof(TComponent));

        return MountComponentAsync(component, parameters, cancellationToken);
    }

    internal async Task<RenderSnapshot> MountComponentAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TComponent>(TComponent component, ParameterView parameters, CancellationToken cancellationToken)
        where TComponent : IComponent
    {
        var componentId = AssignRootComponentId(component);
        _rootComponentId = componentId;

        var tcs = new TaskCompletionSource<RenderSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
        _pendingRender = tcs;

        try
        {
            await Dispatcher.InvokeAsync(async () =>
            {
                await RenderRootComponentAsync(componentId, parameters).ConfigureAwait(false);
            }).ConfigureAwait(false);
            return await tcs.Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _logger.LogComponentMountingCancelled();
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogErrorMountingComponent(ex, typeof(TComponent).Name);
            _pendingRender?.TrySetException(ex);
            throw;
        }
        finally
        {
            _pendingRender = null;
        }
    }

    public IDisposable Subscribe(IObserver<RenderSnapshot> observer)
    {
        ArgumentNullException.ThrowIfNull(observer);

        RenderSnapshot snapshot;
        IDisposable subscription;
        lock (_observersSync)
        {
            if (_disposed)
            {
                snapshot = _lastSnapshot;
                subscription = NoopDisposable.Instance;
            }
            else
            {
                _observers.Add(observer);
                snapshot = _lastSnapshot;
                subscription = new Subscription(this, observer);
            }
        }

        observer.OnNext(snapshot);

        if (_disposed)
        {
            observer.OnCompleted();
        }

        return subscription;
    }

    protected override Task UpdateDisplayAsync(in RenderBatch batch)
    {
        try
        {
            // Blazor already diffed the render trees: a batch without edits or disposals left the tree as it was, so the
            // tree version, which tells the display whether to repaint, only moves when one of them is there. It moves
            // before the edits are applied, so that a batch that fails half way still counts as a change.
            if (batch.DisposedComponentIDs.Count > 0)
            {
                _treeVersion++;
            }

            // Process updated components
            var updatedComponents = batch.UpdatedComponents;
            var updatedComponentsArray = updatedComponents.Array;
            var updatedComponentsCount = updatedComponents.Count;
            for (var i = 0; i < updatedComponentsCount; i++)
            {
                var diff = updatedComponentsArray[i];
                if (diff.Edits.Count > 0)
                {
                    _treeVersion++;
                }

                try
                {
                    ApplyComponentEdits(batch, diff);
                }
                catch (Exception ex)
                {
                    _logger.LogErrorApplyingComponentEdits(ex, diff.ComponentId);
                    throw;
                }
            }

            // Process disposed components
            var disposedComponentIds = batch.DisposedComponentIDs;
            var disposedComponentIdsArray = disposedComponentIds.Array;
            var disposedComponentIdsCount = disposedComponentIds.Count;
            for (var i = 0; i < disposedComponentIdsCount; i++)
            {
                var componentId = disposedComponentIdsArray[i];
                _componentRoots.Remove(componentId);
            }

            var snapshot = CreateSnapshot();
            _lastSnapshot = snapshot;
            _pendingRender?.TrySetResult(snapshot);
            _pendingRender = null;

            EnqueueObserverNotification(snapshot);

            return Task.CompletedTask;
        }
        catch (Exception ex)
        {
            _logger.LogErrorInUpdateDisplayAsync(ex);
            _pendingRender?.TrySetException(ex);
            _pendingRender = null;
            throw;
        }
    }

    protected override void HandleException(Exception exception)
    {
        _logger.LogErrorDuringRendering(exception);
        NotifyError(exception);
        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception).Throw();
    }

    private void ApplyComponentEdits(in RenderBatch batch, RenderTreeDiff diff)
    {
        var slot = GetOrCreateComponentSlot(diff.ComponentId);
        ResetCursor(slot);
        var edits = diff.Edits;
        var offset = edits.Offset;
        var permutation = new List<(int From, int To)>();
        for (var i = 0; i < edits.Count; i++)
        {
            var edit = edits.Array[i + offset];
            switch (edit.Type)
            {
                case RenderTreeEditType.PrependFrame:
                    ApplyPrependFrameEdit(batch, edit);
                    break;
                case RenderTreeEditType.RemoveFrame:
                    ApplyRemoveFrameEdit(edit);
                    break;
                case RenderTreeEditType.SetAttribute:
                    ApplySetAttributeEdit(batch, edit);
                    break;
                case RenderTreeEditType.RemoveAttribute:
                    ApplyRemoveAttributeEdit(edit);
                    break;
                case RenderTreeEditType.UpdateText:
                    ApplyUpdateTextEdit(batch, edit);
                    break;
                case RenderTreeEditType.StepIn:
                    ApplyStepInEdit(edit);
                    break;
                case RenderTreeEditType.StepOut:
                    ApplyStepOutEdit();
                    break;
                case RenderTreeEditType.PermutationListEntry:
                    permutation.Add((edit.SiblingIndex, edit.MoveToSiblingIndex));
                    break;
                case RenderTreeEditType.PermutationListEnd:
                    _cursor.Peek().PermuteChildren(permutation);
                    permutation.Clear();
                    break;
            }
        }
    }

    private void ApplyPrependFrameEdit(in RenderBatch batch, RenderTreeEdit edit)
    {
        var parent = _cursor.Peek();
        var referenceFrame = batch.ReferenceFrames.Array[edit.ReferenceFrameIndex];
        if (referenceFrame.FrameType == RenderTreeFrameType.Attribute)
        {
            ApplyAttributeFrame(parent, referenceFrame);
            return;
        }

        var (child, _) = BuildSubtree(batch.ReferenceFrames, edit.ReferenceFrameIndex);
        var siblingIndex = edit.SiblingIndex;
        InsertRenderedChild(parent, ref siblingIndex, child);
    }

    // Blazor's sibling indices count rendered nodes, not RenderFragment regions.
    // Keep regions transparent for insertion/removal as well as attribute updates.
    private static void InsertRenderedChild(VNode parent, ref int index, VNode child)
    {
        if (child.Kind == VNodeKind.Region)
        {
            foreach (var descendant in child.Children)
            {
                InsertRenderedChild(parent, ref index, descendant);
            }
        }
        else
        {
            parent.InsertChild(index++, child);
        }
    }

    private void ApplyRemoveFrameEdit(RenderTreeEdit edit)
    {
        var parent = _cursor.Peek();
        parent.RemoveChildAt(edit.SiblingIndex);
    }

    private void ApplySetAttributeEdit(in RenderBatch batch, RenderTreeEdit edit)
    {
        var parent = _cursor.Peek();
        var frame = batch.ReferenceFrames.Array[edit.ReferenceFrameIndex];
        Debug.Assert(frame.FrameType == RenderTreeFrameType.Attribute, "SetAttribute edit must reference an Attribute frame.");
        var child = BFSNonRegionChildren(parent).ElementAt(edit.SiblingIndex);
        ApplyAttributeFrame(child, frame);
    }

    private void ApplyRemoveAttributeEdit(RenderTreeEdit edit)
    {
        // RemoveAttribute edits carry only the name; ReferenceFrameIndex is unset.
        var parent = _cursor.Peek();
        var name = edit.RemovedAttributeName!;
        var child = BFSNonRegionChildren(parent).ElementAt(edit.SiblingIndex);
        child.RemoveEvent(name);
        child.RemoveAttribute(name);
        if (IsKeyAttribute(name))
        {
            parent.SetKey(null);
        }
    }

    private void ApplyUpdateTextEdit(in RenderBatch batch, RenderTreeEdit edit)
    {
        var parent = _cursor.Peek();
        var child = BFSNonRegionChildren(parent).ElementAt(edit.SiblingIndex);
        var frame = batch.ReferenceFrames.Array[edit.ReferenceFrameIndex];
        var textContent = frame.FrameType == RenderTreeFrameType.Text
            ? frame.TextContent
            : frame.MarkupContent;
        child.SetText(textContent);
    }

    private void ApplyStepInEdit(RenderTreeEdit edit)
    {
        var vnode = _cursor.Peek();
        var child = BFSNonRegionChildren(vnode).ElementAt(edit.SiblingIndex);
        _cursor.Push(child);

        return;
    }

    private void ApplyStepOutEdit()
    {
        Debug.Assert(_cursor.Count > 0, "Cursor should not be empty after applying edits.");
        _cursor.Pop();
        return;
    }

    private (VNode Node, int NextIndex) BuildSubtree(ArrayRange<RenderTreeFrame> frames, int index)
    {
        var frame = frames.Array[index];
        switch (frame.FrameType)
        {
            case RenderTreeFrameType.Element:
            {
                var element = VNode.CreateElement(frame.ElementName!);
                element.SetKey(frame.ElementKey?.ToString());
                var end = index + frame.ElementSubtreeLength;
                index++;

                while (index < end && frames.Array[index].FrameType == RenderTreeFrameType.Attribute)
                {
                    var attribute = frames.Array[index];
                    if (attribute.AttributeEventHandlerId != 0)
                    {
                        element.SetEvent(attribute.AttributeName!, attribute.AttributeEventHandlerId);
                    }
                    else
                    {
                        var value = FormatAttributeValue(attribute.AttributeValue);
                        element.SetAttribute(attribute.AttributeName!, value);
                    }

                    index++;
                }

                while (index < end)
                {
                    var (child, next) = BuildSubtree(frames, index);
                    var childIndex = element.Children.Count;
                    InsertRenderedChild(element, ref childIndex, child);
                    index = next;
                }

                return (element, index);
            }

            case RenderTreeFrameType.Text:
                return (VNode.CreateText(frame.TextContent), index + 1);

            case RenderTreeFrameType.Markup:
                if (HtmlVdomConverter.TryConvert(frame.MarkupContent, out var vnode) && vnode is not null)
                {
                    return (vnode, index + 1);
                }
                else
                {
                    return (VNode.CreateText(frame.MarkupContent), index + 1);
                }

            case RenderTreeFrameType.Region:
            {
                var region = VNode.CreateRegion();
                var end = index + frame.RegionSubtreeLength;
                index++;

                while (index < end)
                {
                    var (child, next) = BuildSubtree(frames, index);
                    region.AddChild(child);
                    index = next;
                }

                return (region, index);
            }

            case RenderTreeFrameType.Component:
            {
                var componentId = frame.ComponentId;
                var component = VNode.CreateComponent();
                component.SetKey(frame.ComponentKey?.ToString());
                component.SetAttribute("component-id", componentId.ToString(CultureInfo.InvariantCulture));
                if (frame.ComponentType is not null)
                {
                    component.SetAttribute("component-type", frame.ComponentType.FullName);
                }

                var end = index + frame.ComponentSubtreeLength;
                index++;

                while (index < end && frames.Array[index].FrameType == RenderTreeFrameType.Attribute)
                {
                    var attribute = frames.Array[index];
                    if (attribute.AttributeEventHandlerId == 0)
                    {
                        var value = FormatAttributeValue(attribute.AttributeValue);
                        component.SetAttribute(attribute.AttributeName!, value);
                    }

                    index++;
                }

                index = end;
                return (component, index);
            }

            default:
                return (VNode.CreateRegion(), index + 1);
        }
    }

    /// <summary>
    /// BFS traversal to yield all non-region first-level children of a VNode. Grandchildren of none-region children are not included.
    /// </summary>
    private IEnumerable<VNode> BFSNonRegionChildren(VNode node)
    {
        foreach (var child in node.Children)
        {
            if (child.Kind != VNodeKind.Region)
            {
                yield return child;
            }
            else
            {
                foreach (var grandchild in BFSNonRegionChildren(child))
                {
                    yield return grandchild;
                }
            }
        }
    }

    private void ResetCursor(VNode root)
    {
        _cursor.Clear();
        _cursor.Push(root);
    }

    private VNode GetOrCreateComponentSlot(int componentId)
    {
        if (_componentRoots.TryGetValue(componentId, out var node))
        {
            return node;
        }

        var slot = VNode.CreateComponent();
        slot.SetAttribute("component-id", componentId.ToString(CultureInfo.InvariantCulture));
        _componentRoots[componentId] = slot;
        return slot;
    }

    private RenderSnapshot CreateSnapshot()
    {
        var treeVersion = _treeVersion;
        _snapshotFailed = false;
        var sequence = Interlocked.Increment(ref _snapshotSequence);
        var snapshot = CreateSnapshotCore(sequence) with { Sequence = sequence, TreeVersion = treeVersion };
        _snapshotTreeVersion = _snapshotFailed ? null : treeVersion;
        _lastSnapshot = snapshot;
        NotifyTrackers(snapshot);
        return snapshot;
    }

    /// <summary>
    /// Starts telling <paramref name="tracker"/> about every snapshot this renderer records, on the dispatcher in the
    /// work item that records it, beginning with the current one. Event dispatch resolves handler ids from the same
    /// snapshot (<see cref="DispatchEventAsync"/>), so the tracker never trails the render that events go to.
    /// </summary>
    /// <returns>A task that completes once the tracker has the current snapshot, with the subscription that stops it.</returns>
    internal Task<IDisposable> TrackAsync(IRenderTracker tracker)
    {
        ArgumentNullException.ThrowIfNull(tracker);
        ObjectDisposedException.ThrowIf(_disposed, this);

        return Dispatcher.InvokeAsync<IDisposable>(() =>
        {
            ImmutableInterlocked.Update(ref _trackers, trackers => trackers.Add(tracker));
            NotifyTracker(tracker, _lastSnapshot);
            return new Tracking(() => ImmutableInterlocked.Update(ref _trackers, trackers => trackers.Remove(tracker)));
        });
    }

    private void NotifyTrackers(RenderSnapshot snapshot)
    {
        foreach (var tracker in _trackers)
        {
            NotifyTracker(tracker, snapshot);
        }
    }

    private void NotifyTracker(IRenderTracker tracker, RenderSnapshot snapshot)
    {
        try
        {
            tracker.OnRender(snapshot);
        }
        catch (Exception ex)
        {
            _logger.LogErrorNotifyingObserverOfSnapshot(ex);
        }
    }

    private RenderSnapshot CreateSnapshotCore(long sequence)
    {
        try
        {
            if (_rootComponentId == -1 || !_componentRoots.TryGetValue(_rootComponentId, out var componentNode))
            {
                ClearSnapshotAccessors();
                return RenderSnapshot.Empty;
            }

            var rootNode = CreateRenderableRoot(componentNode);
            if (rootNode is null)
            {
                ClearSnapshotAccessors();
                return RenderSnapshot.Empty;
            }

            _vnodeIdAccessor?.UpdateSnapshot(rootNode);
            return new RenderSnapshot(rootNode, new VdomFrameSource(rootNode, sequence, _layouter), Array.Empty<IAnimatedConsoleRenderable>());
        }
        catch (Exception ex)
        {
            _logger.LogErrorCreatingRenderSnapshot(ex);
            _snapshotFailed = true;
            return RenderSnapshot.Empty;
        }
    }

    // Nothing is mounted: there is no tree and no layout.
    private void ClearSnapshotAccessors()
    {
        _vnodeIdAccessor?.UpdateSnapshot(null);
        _vnodeLayoutAccessor?.UpdateSnapshot(null, null);
    }

    private VNode? CreateRenderableRoot(VNode node)
    {
        var visitedComponents = new HashSet<int>();
        var nodeId = TryGetComponentId(node);
        if (nodeId.HasValue)
        {
            visitedComponents.Add(nodeId.Value);
        }

        var collected = CollectRenderableChildren(node, visitedComponents);
        return collected.Count switch
        {
            0 => null,
            1 => collected[0],
            _ => RetainDivWrapper(collected),
        };
    }

    private List<VNode> CollectRenderableChildren(VNode node, HashSet<int> visitedComponents)
    {
        var result = new List<VNode>();
        foreach (var child in node.Children)
        {
            child.Parent = node;
            EnumerateRenderableSubtree(child, visitedComponents, result);
        }

        return result;
    }

    private void EnumerateRenderableSubtree(VNode node, HashSet<int> visitedComponents, List<VNode> result)
    {
        switch (node.Kind)
        {
            case VNodeKind.Element:
                result.Add(node.Snapshot ??= WithSlot(node, CloneElementWithRenderableChildren(node, visitedComponents)));
                break;
            case VNodeKind.Text:
                result.Add(node.Snapshot ??= WithSlot(node, CloneText(node)));
                break;
            case VNodeKind.Component:
                EnumerateComponentRenderableChildren(node, visitedComponents, result);
                break;
            default:
                foreach (var child in node.Children)
                {
                    child.Parent = node;
                    EnumerateRenderableSubtree(child, visitedComponents, result);
                }
                break;
        }
    }

    private void EnumerateComponentRenderableChildren(VNode node, HashSet<int> visitedComponents, List<VNode> result)
    {
        var childId = TryGetComponentId(node);

        // The component's own tree hangs off this node, so that its changes reach the root. The link must exist before
        // the component first renders, or that render leaves the copies above it in place.
        if (childId.HasValue)
        {
            GetOrCreateComponentSlot(childId.Value).Parent = node;
        }

        if (childId.HasValue && !visitedComponents.Contains(childId.Value) && _componentRoots.TryGetValue(childId.Value, out var componentRoot) && componentRoot.Children.Count > 0)
        {
            visitedComponents.Add(childId.Value);
            var descendants = CollectRenderableChildren(componentRoot, visitedComponents);
            TryApplyComponentKey(node.Key, descendants);
            result.AddRange(descendants);
            visitedComponents.Remove(childId.Value);
            return;
        }

        foreach (var child in node.Children)
        {
            child.Parent = node;
            EnumerateRenderableSubtree(child, visitedComponents, result);
        }
    }

    private static VNode WithSlot(VNode live, VNode copy)
    {
        copy.Slot = live.Slot ??= new WidgetSlot();
        return copy;
    }

    private static VNode CloneText(VNode text)
    {
        var clone = VNode.CreateText(text.Text);
        clone.ID = text.ID;
        return clone;
    }

    private VNode CloneElementWithRenderableChildren(VNode element, HashSet<int> visitedComponents)
    {
        var tagName = element.TagName;
        if (string.IsNullOrWhiteSpace(tagName))
        {
            _logger.LogElementVNodeMissingTagName();
            throw new InvalidOperationException("Element VNodes must define a tag name.");
        }

        var clone = VNode.CreateElement(tagName);
        clone.ID = element.ID;
        if (!string.IsNullOrWhiteSpace(element.Key))
        {
            clone.SetKey(element.Key);
        }

        foreach (var attribute in element.Attributes)
        {
            clone.SetAttribute(attribute.Key, attribute.Value);
        }

        foreach (var @event in element.Events)
        {
            clone.SetEvent(@event.Name, @event.HandlerId, @event.Options);
        }

        var nestedChildren = new List<VNode>();
        foreach (var child in element.Children)
        {
            child.Parent = element;
            EnumerateRenderableSubtree(child, visitedComponents, nestedChildren);
        }

        foreach (var nested in nestedChildren)
        {
            clone.AddChild(nested);
        }

        return clone;
    }

    private static void TryApplyComponentKey(string? componentKey, List<VNode> descendants)
    {
        if (string.IsNullOrWhiteSpace(componentKey) || descendants.Count == 0)
        {
            return;
        }

        for (var i = 0; i < descendants.Count; i++)
        {
            var descendant = descendants[i];
            if (descendant.Kind == VNodeKind.Element && string.IsNullOrWhiteSpace(descendant.Key))
            {
                descendants[i] = descendant.WithKey(componentKey);
                return;
            }
        }
    }

    /// <summary>Marks the div that groups a component's multiple root nodes; it is not authored markup.</summary>
    internal const string ComponentWrapperAttribute = "data-component-wrapper";

    // The wrapper has no live node: it is reused while its children are, and otherwise keeps its id and widget slot.
    private VNode RetainDivWrapper(List<VNode> children)
    {
        if (_wrapper is { } previous && previous.Children.SequenceEqual(children, ReferenceEqualityComparer.Instance))
        {
            return previous;
        }

        var wrapper = CreateDivWrapper(children);
        wrapper.Slot = _wrapper?.Slot ?? new WidgetSlot();
        if (_wrapper is not null)
        {
            wrapper.ID = _wrapper.ID;
        }

        return _wrapper = wrapper;
    }

    private static VNode CreateDivWrapper(List<VNode> children)
    {
        var wrapper = VNode.CreateElement("div");
        wrapper.SetAttribute(ComponentWrapperAttribute, "true");
        foreach (var child in children)
        {
            wrapper.AddChild(child);
        }

        return wrapper;
    }

    private static int? TryGetComponentId(VNode node)
    {
        if (node.Attributes.TryGetValue("component-id", out var value)
            && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var componentId))
        {
            return componentId;
        }

        return null;
    }

    private static void ApplyAttributeFrame(VNode parent, RenderTreeFrame frame)
    {
        if (frame.AttributeEventHandlerId != 0)
        {
            parent.SetEvent(frame.AttributeName!, frame.AttributeEventHandlerId);
            return;
        }

        var value = FormatAttributeValue(frame.AttributeValue);
        parent.SetAttribute(frame.AttributeName!, value);
        if (IsKeyAttribute(frame.AttributeName!))
        {
            parent.SetKey(string.IsNullOrWhiteSpace(value) ? null : value);
        }
    }

    private static bool IsKeyAttribute(string name)
        => string.Equals(name, "key", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "data-key", StringComparison.OrdinalIgnoreCase);

    private static readonly string TrueString = "true";
    private static readonly string FalseString = "false";

    private static string? FormatAttributeValue(object? value)
    {
        if (value is null)
        {
            return null;
        }

        if (value is string s)
        {
            return s;
        }

        if (value is bool b)
        {
            return b ? TrueString : FalseString;
        }

        if (value is IFormattable formattable)
        {
            return formattable.ToString(null, CultureInfo.InvariantCulture);
        }

        return value.ToString() ?? string.Empty;
    }

    /// <summary>
    /// One render: its tree, and the source the frame loop paints it from. The source lays the tree out when it is
    /// painted, so a render that a later one replaces before it is painted is never laid out.
    /// </summary>
    /// <param name="Root">The rendered tree, or <see langword="null"/> when nothing is mounted.</param>
    /// <param name="Source">What the frame loop paints, or <see langword="null"/> when nothing is mounted.</param>
    /// <param name="AnimatedRenderables">
    /// Animated content known when the snapshot was made. Renders find theirs when they are laid out
    /// (<see cref="VdomFrameSource.CurrentLayout"/>); this is for sources that are not laid out lazily.
    /// </param>
    public readonly record struct RenderSnapshot(VNode? Root, FrameSource? Source, IReadOnlyCollection<IAnimatedConsoleRenderable> AnimatedRenderables)
    {
        public static RenderSnapshot Empty { get; } = new(null, null, Array.Empty<IAnimatedConsoleRenderable>());

        /// <summary>Creation order: a snapshot with a higher value reflects a later render.</summary>
        internal long Sequence { get; init; }

        /// <summary>
        /// The version of the tree this snapshot shows: it changes only when a render changed the tree, so two snapshots
        /// with the same value look the same. 0 when unknown.
        /// </summary>
        internal long TreeVersion { get; init; }
    }

    private void NotifyObservers(RenderSnapshot snapshot)
    {
        NotifyObserversInternal(observer => observer.OnNext(snapshot), ex => _logger.LogErrorNotifyingObserverOfSnapshot(ex));
    }

    private void EnqueueObserverNotification(RenderSnapshot snapshot)
    {
        lock (_observerNotificationSync)
        {
            _pendingObserverSnapshot = snapshot;
            if (_observerNotificationScheduled)
            {
                return;
            }

            _observerNotificationScheduled = true;
        }

        _ = Task.Run(ProcessObserverNotifications);
    }

    private void ProcessObserverNotifications()
    {
        while (true)
        {
            RenderSnapshot snapshot;
            lock (_observerNotificationSync)
            {
                if (_pendingObserverSnapshot is not { } pendingSnapshot)
                {
                    _observerNotificationScheduled = false;
                    return;
                }

                snapshot = pendingSnapshot;
                _pendingObserverSnapshot = null;
            }

            try
            {
                NotifyObservers(snapshot);
            }
            catch (Exception ex)
            {
                _logger.LogErrorNotifyingObserverOfSnapshot(ex);
            }
        }
    }

    private void NotifyError(Exception exception)
    {
        NotifyObserversInternal(observer => observer.OnError(exception), ex => _logger.LogErrorNotifyingObserverOfError(ex));
    }

    private void NotifyObserversInternal(Action<IObserver<RenderSnapshot>> action, Action<Exception> errorLogger)
    {
        IObserver<RenderSnapshot>[] observers;
        lock (_observersSync)
        {
            if (_observers.Count == 0)
            {
                return;
            }

            observers = [.. _observers];
        }

        foreach (var observer in observers)
        {
            try
            {
                action(observer);
            }
            catch (Exception ex)
            {
                errorLogger(ex);
            }
        }
    }

    /// <summary>
    /// Dispatches an event to the handler that <paramref name="resolveHandlerId"/> picks from the root of the current
    /// render, without waiting for the handler to finish. Both run in one dispatcher work item, so no render can replace
    /// the id in between: the renderer records a render's snapshot in the same batch in which Blazor retires the ids
    /// it replaced. Callers name the node, not the id: a focus target read off the dispatcher, or a frame on screen, can be older.
    /// </summary>
    /// <returns>
    /// A task that completes once the handler's synchronous part (and any render it queued) has run, with
    /// <see langword="false"/> when <paramref name="resolveHandlerId"/> found no handler (the node is gone, or no longer
    /// handles the event). It faults only when the resolved id is unknown (<see cref="ArgumentException"/> with
    /// <c>ParamName == "eventHandlerId"</c>). A handler that throws, before or after its first <c>await</c>, does not
    /// fault it: the renderer reports that failure to its observers instead.
    /// </returns>
    internal Task<bool> DispatchEventAsync(Func<VNode?, ulong?> resolveHandlerId, EventArgs eventArgs)
    {
        ArgumentNullException.ThrowIfNull(resolveHandlerId);
        ArgumentNullException.ThrowIfNull(eventArgs);

        return Dispatcher.InvokeAsync(() =>
        {
            if (resolveHandlerId(_lastSnapshot.Root) is not { } handlerId || handlerId == 0)
            {
                return false;
            }

            ObserveCompletion(base.DispatchEventAsync(handlerId, default, eventArgs));
            return true;
        });
    }

    // The base dispatch returns a faulted task when the handler throws, whether before or after its first await.
    // HandleException has already reported the failure by the time this task faults, so only observe it.
    private void ObserveCompletion(Task completion)
    {
        if (!completion.IsCompletedSuccessfully)
        {
            _ = ObserveAsync(completion);
        }

        async Task ObserveAsync(Task task)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogEventHandlerFaultObserved(ex);
            }
        }
    }

    private void CompleteObservers()
    {
        IObserver<RenderSnapshot>[] observers;
        lock (_observersSync)
        {
            if (_observers.Count == 0)
            {
                return;
            }

            observers = [.. _observers];
            _observers.Clear();
        }

        foreach (var observer in observers)
        {
            try
            {
                observer.OnCompleted();
            }
            catch (Exception ex)
            {
                _logger.LogErrorCompletingObserver(ex);
            }
        }
    }

    private void Unsubscribe(IObserver<RenderSnapshot> observer)
    {
        lock (_observersSync)
        {
            _observers.Remove(observer);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            lock (_observersSync)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
            }

            try
            {
                CompleteObservers();
            }
            catch (Exception ex)
            {
                _logger.LogErrorCompletingObserversDuringDispose(ex);
            }

            _trackers = [];

            _componentRoots.Clear();
            _cursor.Clear();
            _pendingRender?.TrySetCanceled();
            _pendingRender = null;
            lock (_observerNotificationSync)
            {
                _pendingObserverSnapshot = null;
            }
        }

        base.Dispose(disposing);
    }

    private sealed class Subscription(
        ConsoleRenderer owner,
        IObserver<ConsoleRenderer.RenderSnapshot> observer)
        : IDisposable
    {
        private IObserver<RenderSnapshot>? _observer = observer;

        public void Dispose()
        {
            var observer = Interlocked.Exchange(ref _observer, null);
            if (observer is not null)
            {
                owner.Unsubscribe(observer);
            }
        }
    }

    private sealed class Tracking(Action untrack) : IDisposable
    {
        private Action? _untrack = untrack;

        public void Dispose() => Interlocked.Exchange(ref _untrack, null)?.Invoke();
    }

    private sealed class NoopDisposable : IDisposable
    {
        public static readonly NoopDisposable Instance = new();

        private NoopDisposable()
        {
        }

        public void Dispose()
        {
        }
    }
}
#pragma warning restore BL0006
