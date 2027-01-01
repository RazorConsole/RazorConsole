# How RazorConsole Components are Rendered in the Browser - JavaScript Interop with .NET WASM

The preview examples on the RazorConsole website are not pre-recorded videos or static images—they are fully interactive, real-time rendered components running directly in your browser. These live demonstrations are powered by the exact same RazorConsole rendering pipeline used in console applications, but executed via .NET WebAssembly (WASM) in the browser environment.

This document explains how the RazorConsole website delivers these live, interactive component demonstrations by integrating xterm.js terminals with .NET WASM components through JavaScript interop. The website showcases RazorConsole components (like TextInput, Select, Table, etc.) running in real-time within browser terminals, where users can interact with fully functional Razor components that render to ANSI output and respond to keyboard events just as they would in a native console application.

## Architecture Overview

RazorConsole uses a bi-directional JavaScript interop pattern where:

1. **Frontend (React/TypeScript)**: Creates and manages xterm.js terminal instances
2. **JavaScript Bridge**: Provides interop functions between browser and WASM
3. **.NET WASM Runtime**: Handles component rendering and keyboard events
4. **Rendering Pipeline**: Converts Razor components to ANSI escape sequences

## Complete Interop Flow

```mermaid
sequenceDiagram
    participant User
    participant React as React Component
    participant XTerm as xterm.js Terminal
    participant Interop as wasmTerminal.ts
    participant MainJS as main.js
    participant Bridge as JSImport/JSExport
    participant Program as Program.cs
    participant Renderer as RazorConsoleRenderer
    participant ConsoleRenderer
    participant Component as Razor Component
    participant Pipeline as Rendering Pipeline
    participant ANSI as ANSI Sequences
    participant Display as Terminal Display

    Note over React,Display: Initialization Flow
    React->>XTerm: Create terminal instance
    XTerm->>Interop: registerTerminalInstance(elementId, terminal)
    Interop->>React: Terminal registered
    React->>MainJS: registerComponent(elementID)
    MainJS->>Bridge: Call WASM export
    Bridge->>Program: RegisterComponent(elementID)
    Program->>Renderer: Create RazorConsoleRenderer<T>()
    Renderer->>ConsoleRenderer: Initialize renderer
    ConsoleRenderer->>Component: Mount component
    Component->>Pipeline: Render to VNode
    Pipeline->>ConsoleRenderer: Create RenderSnapshot
    ConsoleRenderer->>Renderer: Initial render complete

    Note over User,Display: Input Flow
    User->>XTerm: Type, paste or use the mouse
    XTerm->>Interop: onData(data) (VT input)
    Interop->>MainJS: handleTerminalInput(elementId, data)
    MainJS->>Bridge: Call WASM export
    Bridge->>Program: HandleTerminalInput(elementId, data)
    Program->>Renderer: HandleTerminalInputAsync(data)
    Renderer->>Renderer: TerminalInputDecoder → input events
    Renderer->>ConsoleRenderer: InputRouter dispatches keys and mouse
    ConsoleRenderer->>Component: Dispatch event
    Component->>Component: State change
    Component->>Pipeline: Re-render
    Pipeline->>ConsoleRenderer: New RenderSnapshot
    ConsoleRenderer->>Renderer: OnNext(snapshot)

    Note over Renderer,Display: Rendering Flow
    Renderer->>Pipeline: Translate VNode to IRenderable
    Pipeline->>Renderer: IRenderable + ANSI
    Renderer->>Bridge: WriteToTerminal(componentId, ansiOutput)
    Bridge->>MainJS: writeToTerminal(componentName, data)
    MainJS->>Interop: forwardToTerminal(elementId, text)
    Interop->>XTerm: terminal.write(text)
    XTerm->>Display: Render ANSI sequences

    Note right of Bridge: Bi-directional communication:<br/>- JS → WASM: VT input, resize, registration<br/>- WASM → JS: ANSI output, terminal commands

    Note right of Pipeline: Rendering pipeline:<br/>1. VNode tree from component<br/>2. Widget translation, layout and paint into terminal cells<br/>3. Spectre.Console writes the cells as ANSI<br/>4. ANSI sent back to browser
```

## Component Registration Sequence

```mermaid
sequenceDiagram
    participant React as TerminalView / WebTerminal
    participant Interop as wasmTerminal.ts
    participant MainJS as main.js
    participant WASM as .NET WASM
    participant Renderer as RazorConsoleRenderer
    participant ConsoleRenderer
    participant Services as ServiceProvider
    participant Component as Razor Component
    participant XTerm as xterm.js

    React->>React: Create xterm.js terminal
    React->>Interop: transport.connect(sink, size)
    Interop->>MainJS: createRuntimeAndGetExports()
    Interop->>Interop: Store the sink for this instance
    Interop->>WASM: Registry.RegisterComponent(instanceId, componentId, cols, rows)

    WASM->>Renderer: new RazorConsoleRenderer<T>(elementID)
    Renderer->>Services: Create ServiceCollection
    Services->>Services: Add ConsoleRenderer
    Services->>Services: Add KeyboardEventManager
    Services->>Services: Add FocusManager
    Services->>Services: Add WidgetTranslationContext and LayoutEngine
    Services->>Renderer: Build ServiceProvider

    Renderer->>ConsoleRenderer: Get service
    ConsoleRenderer->>Component: MountComponentAsync<T>()
    Component->>ConsoleRenderer: Render component
    ConsoleRenderer->>Renderer: Return RenderSnapshot

    Renderer->>ConsoleRenderer: Subscribe(this)
    ConsoleRenderer->>Renderer: OnNext(initial snapshot)
    Renderer->>Renderer: Render to ANSI
    Renderer->>Interop: WriteToTerminal(elementId, ansi)

    Interop->>React: TerminalConnection (input, resize, close)
    React->>XTerm: terminal.onData(...) / onResize(...)

    Note right of Renderer: Each component gets:<br/>- Own renderer instance<br/>- Own service provider<br/>- Own keyboard event manager<br/>- Own focus manager
```

## Event Loop Cycle

```mermaid
flowchart LR
    A[User presses key in terminal] --> B[XTerm.js captures keyboard event]
    B --> C[JavaScript interop forwards to WASM]
    C --> D[.NET processes event and updates component state]
    D --> E[Component re-renders to new ANSI output]
    E --> F[ANSI sent back through interop to terminal]
    F --> G[xterm.js displays updated content]
    G --> A

    style A fill:#e1f5ff
    style G fill:#d4edda
    Note1[This cycle repeats for each<br/>user interaction, creating<br/>a reactive UI experience]
```

## Component Lifecycle Flow

### 1. Terminal Creation and Registration

The terminal is the shared `@razorconsole/workbench` package in `website/workbench`. It knows nothing about WASM: a `WebTerminal` (or its React wrapper, `TerminalView`) opens xterm.js in a host element and connects it to an app through a `TerminalTransport`:

```typescript
// website/workbench/src/transport.ts
export interface TerminalTransport {
  connect(sink: TerminalSink, size: TerminalSize): Promise<TerminalConnection>
}
```

The app writes ANSI to the `sink`; the returned connection takes `input`, `resize` and `close`. With `sizing: "container"` (the website) the columns and rows follow the host element and the app is told. With `sizing: "remote"` the transport sets the size, and the font shrinks or grows so the whole screen stays visible.

xterm.js uses its Unicode 11 widths, because its default gives emoji one cell where RazorConsole's layout gives them two.

#### Diagnostics

The workbench panels (`@razorconsole/workbench/panels`) read an app through a `DiagnosticsSource`: `query(method, params)` takes the read-only methods of the diagnostics protocol, and `screenshot()` returns the screen as SVG. They poll, and only the open panel does. `XTermPreview.tsx` loads them when a reader switches a preview to the workbench; until then nothing is asked. Switching never restarts the component.

The browser never opens a diagnostics endpoint. Instead, the website's `RazorConsoleRenderer` puts the parts of one together itself (`DiagnosticsState`, `DiagnosticsSnapshotObserver`, `DiagnosticsFrameObserver` and `DiagnosticsQueryHandler`, which the endpoint uses too), and `Registry.QueryDiagnostics` and `Registry.Screenshot` answer the page directly with the protocol's JSON. `DiagnosticsActivation` still keeps diagnostics off for every other app in the browser.

### 2. Component Registration in WASM

On the website, `XTermPreview.tsx` passes the transport from `website/src/lib/wasmTerminal.ts`:

```typescript
// wasmTerminal.ts
const { Registry } = await getWasmExports()

// Before registering: the first frame can be written while the component is being registered.
sinks.set(instanceId, sink)
await Registry.RegisterComponent(instanceId, componentId, cols, rows)
```

This triggers the .NET side component registration:

```csharp
// Program.cs - Registry.RegisterComponent
[JSExport]
public static void RegisterComponent(string elementID)
{
    switch (elementID)
    {
        case "Align":
            _renderers[elementID] = new RazorConsoleRenderer<Align_1>(elementID);
            break;
        // ... other component types
    }
}
```

### 3. Renderer Initialization

Each `RazorConsoleRenderer<T>` instance initializes its own rendering pipeline:

```csharp
// RazorConsoleRenderer.cs - Initialization
private async Task InitializeAsync()
{
    var services = new ServiceCollection();
    
    // Configure services for rendering
    services.TryAddSingleton<ConsoleRenderer>();
    services.TryAddSingleton<KeyboardEventManager>();
    services.TryAddSingleton<FocusManager>();
    
    _serviceProvider = services.BuildServiceProvider();
    _consoleRenderer = _serviceProvider.GetRequiredService<ConsoleRenderer>();
    _keyboardEventManager = _serviceProvider.GetRequiredService<KeyboardEventManager>();
    
    // Mount the component and start rendering
    var snapshot = await _consoleRenderer.MountComponentAsync<TComponent>(ParameterView.Empty, default);
    _consoleRenderer.Subscribe(this);
}
```

## Event Handling Flow

### 4. Input Registration

After the transport connected, `WebTerminal` subscribes to the terminal's `onData` (keys, pastes and SGR mouse reports, as VT input) and `onResize`, and forwards them in order:

```typescript
// website/workbench/src/WebTerminal.ts
const input = attachTerminalInput(
  terminal,
  data => connection.input(data),
  async (cols, rows) => {
    if (ownsSize) await connection.resize({ cols, rows })
  }
)
```

`attachTerminalInput` also sends an empty string after 75 ms without input, so a standalone Escape is resolved.

### 5. Input Processing

`Registry.HandleTerminalInput` hands the data to the component's `RazorConsoleRenderer`, which decodes it with one `TerminalInputDecoder` per terminal (an escape sequence split across chunks is still decoded) and submits the resulting key and mouse events to the app's `InputRouter`, the same router a console app's input goes through:

```csharp
// RazorConsoleRenderer.cs
var events = TerminalInputEvents.Decode(_decoder, data, endOfInput: false);
if (events.Count > 0)
{
    await _input.Submit(events).Completion.ConfigureAwait(false);
}
```

The call returns once the events' handlers have started. Decoded keys are pressed one by one; unlike console input, keys from one chunk are not grouped into a paste.

## Rendering Pipeline

### 6. Component State Updates and Re-rendering

When keyboard events or other state changes occur, the rendering pipeline is triggered:

```csharp
// RazorConsoleRenderer.cs - Render observer
public void OnNext(ConsoleRenderer.RenderSnapshot value)
{
    try
    {
        var sw = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.Yes,
            ColorSystem = ColorSystemSupport.Standard,
            Out = new AnsiConsoleOutput(sw)
        });

        var consoleOption = new RenderOptions(console.Profile.Capabilities, new Size(80, 150));
        var renderable = value.View.RootRenderable;
        console.Write(renderable);
        
        var ansiOutput = sw.ToString();
        
        // Send ANSI output back to JavaScript
        XTermInterop.WriteToTerminal(_componentId, ansiOutput);
        SnapshotRendered?.Invoke(ansiOutput);
    }
    catch (Exception ex)
    {
        // Error handling...
    }
}
```

### 7. ANSI Output Delivery

The rendered ANSI output is sent back to the JavaScript side:

```csharp
// Program.cs - XTermInterop partial class
[SupportedOSPlatform("browser")]
public partial class XTermInterop
{
    [JSImport("writeToTerminal", "main.js")]
    public static partial void WriteToTerminal(string componentName, string data);
}
```

`main.js` passes it to the page, which writes it to the sink of that instance's terminal:

```javascript
// main.js
setModuleImports('main.js', {
    writeToTerminal: (componentName, data) => getTerminalApi().write(componentName, data)
});
```

```typescript
// wasmTerminal.ts
window.razorConsoleTerminal = {
  write: (instanceId, text) => sinks.get(instanceId)?.write(text),
}
```

## Complete Event Loop

The complete interaction flow forms a cycle:

1. **User Input** → xterm.js captures keyboard event
2. **Event Forward** → JavaScript interop forwards to WASM
3. **State Update** → .NET processes event and updates component state
4. **Re-render** → Component re-renders to new ANSI output
5. **Output Display** → ANSI sent back through interop to terminal
6. **Visual Update** → xterm.js displays updated content

## Key Design Patterns

### Bi-directional Communication
- **JS → WASM**: Keyboard events, terminal lifecycle
- **WASM → JS**: ANSI output, terminal commands

### Asynchronous Operations
- Component registration and initialization are async
- Keyboard event handling is async to support complex state updates
- Rendering pipeline handles async component lifecycle

### Resource Management
- Terminal instances are tracked and disposed properly
- Event subscriptions are cleaned up to prevent memory leaks
- WASM components have proper lifecycle management

### Type Safety
- Strong typing between JavaScript and .NET through JSImport/JSExport
- Proper key event mapping between browser events and ConsoleKeyInfo
- ANSI output validation and error handling

This architecture enables RazorConsole to provide a seamless interactive terminal experience while maintaining the benefits of Razor component development patterns.