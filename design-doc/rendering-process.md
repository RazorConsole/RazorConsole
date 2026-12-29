# Rendering Process

This document describes the rendering pipeline in RazorConsole, from Razor component to console output.

## Overview

RazorConsole converts Razor components into console output in these stages:

1. **Component Rendering**: Blazor renders Razor components into a `RenderBatch`.
2. **VDOM Construction**: `ConsoleRenderer` applies the batch to a `VNode` tree and publishes a `RenderSnapshot`: a copy of the tree, and a `VdomFrameSource` that lays it out when it is painted. Rendering stops here; nothing is laid out yet.
3. **Widget Translation**: when the frame loop paints a frame, `FrameLayouter` translates the `VNode` tree into a `Widget` tree, running registered `IWidgetTranslator`s before the built-in translation.
4. **Layout**: `LayoutEngine` measures and arranges the widgets within the terminal viewport and records the bounds of every node. The layout becomes what `IVNodeLayoutAccessor` reports, so input is hit-tested against the layout on screen.
5. **Paint**: the laid-out widgets paint into a `TerminalCanvas` of terminal cells; absolute-positioned widgets paint last, in `z-index` order.
6. **Console Output**: the terminal backend writes the frame; the console backend encodes it as ANSI escape sequences.

The frame loop presents only the newest snapshot, so a render that a later one replaces before its frame is painted is never translated or laid out: an app that renders thousands of times a second is laid out once per frame. A repaint without a new render (an animation) paints the layout it has; a terminal resize or a scroll change lays the same tree out again at the next paint.

Before 1.0 there was also a legacy pipeline that translated `VNode`s straight to Spectre.Console `IRenderable`s through `ITranslationMiddleware`. It could not report element bounds and was removed in 1.0.

## Complete Rendering Flow

```mermaid
sequenceDiagram
    participant Component as Razor Component
    participant Renderer as ConsoleRenderer
    participant VNode as VNode Tree
    participant Translator as WidgetTranslationContext
    participant Layout as LayoutEngine
    participant Canvas as TerminalCanvas
    participant LiveDisplay as Live display
    participant Output as Console Output

    Note over Component,Output: Initial render and every re-render
    Component->>Renderer: RenderBatch (UpdateDisplayAsync)
    Renderer->>VNode: Apply component edits
    Renderer->>Renderer: Copy the changed nodes into a RenderSnapshot (VdomFrameSource)
    Renderer->>LiveDisplay: OnNext(snapshot)
    LiveDisplay->>LiveDisplay: Compare tree versions
    alt Tree changed
        LiveDisplay->>Canvas: Request a frame of the snapshot's source
    else No change
        LiveDisplay->>LiveDisplay: Skip redraw
    end
    Note over Translator,Output: Frame loop, newest snapshot only
    Canvas->>Translator: Translate(root)
    Translator->>Translator: Custom IWidgetTranslators, then built-in translation
    Translator-->>Canvas: Widget tree
    Canvas->>Layout: Layout(widgets, viewport constraints)
    Layout-->>Canvas: LayoutResult (bounds per node), published to IVNodeLayoutAccessor
    Canvas->>Canvas: Paint widgets into cells
    Canvas->>Output: Write changed cells
```

## Component Lifecycle

```mermaid
stateDiagram-v2
    [*] --> Mount: Component Mount

    state Mount {
        [*] --> InstantiateComponent
        InstantiateComponent --> AssignComponentId
        AssignComponentId --> RenderRootComponent
    }

    state Render {
        RenderRootComponent --> BuildRenderTree
        BuildRenderTree --> CreateRenderBatch
        CreateRenderBatch --> UpdateDisplayAsync
        UpdateDisplayAsync --> BuildVNodeTree
        BuildVNodeTree --> CreateSnapshot
    }

    state Update {
        CreateSnapshot --> NotifyObservers
        NotifyObservers --> CompareTreeVersion
        CompareTreeVersion --> TranslateToWidgets
        TranslateToWidgets --> LayoutWidgets
        LayoutWidgets --> PaintCells
        PaintCells --> UpdateConsole
    }

    state Events {
        UpdateConsole --> WaitForInput
        WaitForInput --> InputEvent
        InputEvent --> DispatchEvent
        DispatchEvent --> StateChange
        StateChange --> Render
    }

    Mount --> Render
    Render --> Update
    Update --> Events
    Events --> Render: State change
```

## VDOM Construction Process

```mermaid
flowchart TD
    subgraph Batch["RenderBatch Processing"]
        RenderBatch[RenderBatch]
        Frames[ReferenceFrames]
        Updates[UpdatedComponents]
        Disposed[DisposedComponents]
    end
    
    subgraph Renderer["ConsoleRenderer"]
        Apply[ApplyComponentEdits]
        Build[BuildSubtree]
        Slot[GetOrCreateComponentSlot]
    end
    
    subgraph VNodeTree["VNode Tree"]
        VNode[(VNode)]
        Element[Element]
        Text[Text]
        Comp[Component]
        Region[Region]
    end
    
    RenderBatch --> Apply
    Apply --> Build
    Build --> Build
    Build -->|RenderTreeFrameType.Element| Element
    Build -->|RenderTreeFrameType.Text| Text
    Build -->|RenderTreeFrameType.Component| Comp
    Build -->|RenderTreeFrameType.Region| Region
    
    Element --> Slot
    Comp --> Slot
    Slot --> VNode
    
    note1[Frame types processed:<br/>- Element: Creates VElementNode<br/>- Text: Creates VTextNode<br/>- Markup: Converts HTML to VNode<br/>- Component: Creates placeholder<br/>- Region: Groups children]
    Build -.-> note1
```

## Widget Translation

```mermaid
flowchart TD
    VNode[VNode] --> Custom{Custom IWidgetTranslator<br/>handles it?}
    Custom -->|Yes| CustomWidget[Widget from the translator]
    Custom -->|"No: next(node)"| BuiltIn[Built-in translation]

    BuiltIn -->|Text, span data-text| Text[TextWidget]
    BuiltIn -->|Rows, Columns, Flex, FlexBox| Flex[FlexWidget]
    BuiltIn -->|Panel, Padder, Box| Box[BoxWidget]
    BuiltIn -->|table, Grid| Table[TableWidget]
    BuiltIn -->|Overflow| Scroll[ScrollViewportWidget]
    BuiltIn -->|p, strong, em, code, a| Inline[SpectreWidget with wrapped Markup]
    BuiltIn -->|Charts, Figlet, Spinner, SyntaxHighlighter| Leaf[SpectreWidget leaf]
    BuiltIn -->|Anything else| Stack[StackWidget of children]

    Flex -->|children| VNode
    Box -->|children| VNode
    Table -->|cells| VNode
    Stack -->|children| VNode
```

Translators run for every node that becomes a widget, including children of built-in containers, because containers translate their children through the same `WidgetTranslationContext.Translate`. Content that a built-in element reads directly into one widget, such as the inline run inside a paragraph, does not reach translators. Animated renderables found while translating, such as spinners, are collected so the live display can refresh them on their interval. See [custom-translators.md](custom-translators.md).

## Layout and Paint

`LayoutEngine.Layout` measures the widget tree against the viewport constraints, arranges every widget into a `LayoutRect`, and grows the document to fit absolute-positioned widgets. The resulting `LayoutResult` provides:

- the layout box of every node, which feeds `IVNodeLayoutAccessor`, mouse hit-testing, scrolling, and the diagnostics endpoint. `FrameLayouter` publishes it when a frame is painted, together with the tree it belongs to (`VNodeLayoutAccessor.Root`), and never replaces a newer render's layout with an older one. Mouse input is hit-tested against that tree and layout, the ones on screen; handlers are still resolved on the current render, where an element keeps its id. Animated content is found while translating, so a render's animations start with its first frame;
- `ToFrameSource()`, a `FrameSource` that the render snapshot carries instead of a Spectre `IRenderable`. The frame loop in `FramePresenter` paints the current source into a `TerminalFrame` (a `TerminalCanvas` of cells) for every frame and presents it to an `ITerminal` backend, so animations and scrolling repaint the same source without a new render. `ITerminal` is public: besides `PresentAsync` it reports the terminal's `Size` and `Resized` (which `TerminalMonitor` follows, so layout uses the backend's size), provides the app's `Input` (read by `InputRouter`) and its `Actions` (resolved as `ITerminalActions`). `UseRazorConsole` registers `AnsiTerminal`; an app registers another `ITerminal` singleton after it to replace it (see `examples/CustomTerminal`). `AnsiTerminal`, the console backend, writes frames as ANSI through `AnsiFrameEncoder` and owns the alternate screen buffer and mouse mode, the console's input (`ConsoleTerminalInput`) and resize watching (`ConsoleResizeWatcher`). The encoder compares each frame with the one before cell by cell and writes only the changed span of each row, sets a style only when it changes (fitting colors to the terminal's color system), and writes OSC 8 hyperlinks when the terminal shows them. `AnsiTextTerminal` renders the same ANSI as text for hosts that are not a console; the browser host's `XTermTerminal` uses it to write each frame to the component's xterm.js terminal.

`SpectreWidget` leaves render their Spectre.Console renderable at the width they were given and copy the resulting segments into the canvas cells, so Spectre-backed content takes part in layout like any other widget.

## Update Process

```mermaid
sequenceDiagram
    participant Renderer as ConsoleRenderer
    participant LiveDisplay as ConsoleLiveDisplayContext
    participant Presenter as FramePresenter
    participant Terminal as AnsiTerminal

    Renderer->>LiveDisplay: OnNext(snapshot)
    alt First frame
        LiveDisplay->>Presenter: UpdateTarget(frame)
    else Later frame
        alt Tree version changed
            LiveDisplay->>Presenter: UpdateTarget(frame)
        else No change
            LiveDisplay->>LiveDisplay: Skip redraw
        end
    end
    Presenter->>Presenter: Paint the source into a TerminalFrame
    Presenter->>Terminal: PresentAsync(frame)
    Terminal->>Terminal: Write the lines that changed
```

A snapshot shares the copy of every subtree that did not change with the one before it. An edit drops the copy of its node and of every ancestor, and the next snapshot copies only those, so snapshot nodes are read-only.

Layout follows the same marks. Every live node has a widget slot that its snapshot copies share, so a node whose copy did not change is not translated again, and a changed one is updated in its previous widget where the type allows it. A widget measured with the same constraints returns its size, and an arranged subtree without scroll viewports or absolute widgets is not arranged again. A subtree whose translation depends on more than its nodes (an animation, canvas pixels, a Figlet font that is not registered yet) is always translated, and custom translators turn this reuse off.

Lookups that walk the whole tree (layout boxes and parents, hook ids) are built when something reads them, so a frame nobody inspects does not pay for them. When a later layout already updated the shared widgets, the lookup lays its tree out again apart: in widgets of its own, for the size and scroll offsets it was shown with. Painting an older render (diagnostics) does the same, so neither touches the widgets on screen or the live scroll state.

The trees are not compared: Blazor already diffed the render trees, so the renderer moves the snapshot's tree version only when a render batch has edits or disposed components.

A terminal resize refreshes the snapshot through the same path, so the frame is laid out again at the new size. Render notifications and refreshed snapshots can arrive out of order, so the live display context never replaces a view with one from an earlier render (`FrameSource.RenderSequence`).

### Observers and trackers

The renderer hands its snapshots out in two ways:

- **Observers** (`Subscribe`) display frames: the live display, diagnostics, `HeadlessTerminal` captures. They are notified later, on the thread pool, one after another, with the latest snapshot only. Skipping a render or seeing it a few milliseconds late is harmless for them.
- **Trackers** (`IRenderTracker`, `TrackAsync`) make decisions from render state. Each one is called on the renderer's dispatcher, in the work item that records the snapshot, the one from which event dispatch resolves handler ids. A tracker runs inside the render batch, so it must be quick and must defer anything that runs handlers.

`FocusManager` is a tracker, and it handles focus the way a browser does. The focus is one node of the current render, held by its identity (`VNode.ID`, which stays the same while the renderer keeps the element, and which snapshot copies keep), like `document.activeElement`. The focus key it reports is the element's `@key`, else that identity, so it never changes while the element keeps the focus. It keeps no list of its own: the Tab order is worked out from the current tree when Tab is pressed, and a focus or key event goes to the node with that identity in the render current when it is dispatched. For each render it only looks the focused node up again; when the render removed it, the focus moves to the first focusable element. `FocusChanged` and the `focusin`/`focusout`/`focus` events a render causes are delivered after the batch, in render order. `FocusChanged` always runs on the dispatcher, like the focus events, whichever thread moved the focus.

Mouse hit-testing keeps using the frame the user saw, because the coordinates refer to it; only the handler id comes from the current render.

Every presented `TerminalFrame` carries its `FrameSource` (internal; captured frames in `RazorConsole.Testing`, which derive from the same `TerminalFrame`, have none), which records the render it belongs to (sequence, tree and layout). `ITerminalFrameObserver`s get each frame after the terminal presented it: diagnostics records it and reads the presented cells instead of painting the widgets again, and only paints a frame itself when the display has not presented that source. `HeadlessTerminal` is a backend too: it records the frames the presenter presents (writing them as ANSI as well when `CaptureAnsiOutput` is set), and presents the latest render after each input so a frame records changes the tree does not show, such as a focus move.

## Event Handling and Re-render

```mermaid
sequenceDiagram
    participant User as User Input
    participant Router as InputRouter
    participant KbdMgr as KeyboardEventManager
    participant Focus as FocusManager
    participant Renderer as ConsoleRenderer
    participant Component as Component
    participant Callback as EventCallback

    User->>Router: Input event (console, browser, diagnostics, headless)
    Router->>KbdMgr: HandleKeyAsync(keyInfo)
    KbdMgr->>Focus: GetCurrentFocus()
    Focus->>Focus: Get focus snapshot
    Focus->>KbdMgr: Focus target + handlers

    KbdMgr->>KbdMgr: Process key event
    alt Printable character
        KbdMgr->>KbdMgr: Update text buffer
        KbdMgr->>Renderer: DispatchEventAsync(handlerId, oninput)
    end

    KbdMgr->>Renderer: DispatchEventAsync(handlerId, onkeydown)
    Renderer->>Callback: Invoke event handler
    Callback->>Component: Update state
    Component->>Component: StateHasChanged()
    Component->>Renderer: Trigger re-render

    KbdMgr->>Renderer: DispatchEventAsync(handlerId, onkeyup)

    Renderer->>Renderer: UpdateDisplayAsync()
    Note right of Renderer: Re-render cycle starts
```

All input reaches the app through `InputRouter`, one event at a time and in arrival order. A console app's `ConsoleTerminalInput` reads the console and posts key, key batch and mouse events; keys that are available together (a paste) form one `KeyBatchInputEvent`, applied to a focused input as one `oninput`. The diagnostics endpoint, `HeadlessTerminal` and the browser host `Submit` events to the same router and wait until their handlers have started. Mouse events go to `MouseEventManager`.

