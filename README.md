<div align="center">

<img src="./assets/razor_console logo.svg" alt="RazorConsole Logo" width="128" height="128" />

# RazorConsole

**Build rich, interactive terminal apps with Razor components.**

[![NuGet (Stable)](https://img.shields.io/nuget/v/RazorConsole.Core.svg?style=flat-square&logo=nuget&label=stable)](https://www.nuget.org/packages/RazorConsole.Core)
[![NuGet (Nightly)](https://img.shields.io/nuget/vpre/RazorConsole.Core.svg?style=flat-square&logo=nuget&label=nightly&color=orange)](https://www.nuget.org/packages/RazorConsole.Core/absoluteLatest)
[![NuGet Downloads](https://img.shields.io/nuget/dt/RazorConsole.Core.svg?style=flat-square&logo=nuget)](https://www.nuget.org/packages/RazorConsole.Core)
[![GitHub Release](https://img.shields.io/github/v/release/RazorConsole/RazorConsole?style=flat-square&logo=github)](https://github.com/RazorConsole/RazorConsole/releases)
[![.NET](https://img.shields.io/badge/.NET-8%20%7C%209%20%7C%2010%20%7C%2011-512BD4?style=flat-square)](https://dotnet.microsoft.com/)
[![codecov](https://img.shields.io/codecov/c/github/RazorConsole/RazorConsole?style=flat-square&logo=codecov&token=)](https://codecov.io/gh/RazorConsole/RazorConsole)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg?style=flat-square)](LICENSE)
[![Discord](https://img.shields.io/badge/Discord-Join-5865F2?style=flat-square&logo=discord&logoColor=white)](https://discord.gg/DphHAnJxCM)

[Website](https://razorconsole.com/) · [Quick start](https://razorconsole.com/docs/quick-start/) · [Tutorial](https://razorconsole.com/docs/tutorial/) · [Components](https://razorconsole.com/components/) · [Gallery](https://razorconsole.com/gallery/) · [Release notes](https://razorconsole.com/release-notes/)

</div>

RazorConsole lets you write terminal UIs the way you write Blazor UIs: `.razor` components with parameters, state, event callbacks, `@key`, routing and dependency injection. A layout engine measures and paints every component into terminal cells, so you get flexbox layout, scrolling, overlays, focus, and keyboard **and** mouse input without managing the console yourself. Spectre.Console content such as charts, Figlet text and syntax highlighting renders inside the same layout.

<p align="center">
  <img src="./assets/counter.webp" alt="The Counter example running in a terminal" width="645" />
</p>

## Highlights

- **Razor all the way down**: components, data binding, lifecycle methods, `EventCallback`, routing and `Microsoft.Extensions.Hosting` integration.
- **A real layout engine**: `Box` and `Flex` give you CSS-like sizing, padding, borders, flexbox, absolute positioning and z-index overlays.
- **Built-in scrolling**: set `Overflow="OverflowMode.Scroll"` on a container to get mouse-wheel, keyboard, draggable-scrollbar and programmatic scrolling.
- **Keyboard and mouse**: automatic focus management and Tab order, plus click, drag, wheel and key events with coordinate-aware hit testing.
- **Flicker-free output**: a cell-diffing frame encoder writes only what changed, and opt-in synchronized updates avoid tearing on terminals that support them.
- **Pluggable terminal backends**: render to the console, a browser (xterm.js), a test harness or your own `ITerminal`.
- **Testing and tooling**: `RazorConsole.Testing` for headless and pseudoterminal tests, the `razorconsole` CLI and MCP server, and an agent plugin for AI coding assistants.
- **Hot reload and Native AOT**: edit components while the app runs, and ship self-contained native executables (experimental).

## Quick start

Create a console project and add the package:

```bash
dotnet new console -n HelloRazorConsole
cd HelloRazorConsole
dotnet add package RazorConsole.Core
```

Switch the project to the Razor SDK so `.razor` files compile. In `HelloRazorConsole.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk.Razor">
  <!-- keep the existing properties -->
</Project>
```

Add a component, `Counter.razor`:

```razor
@using RazorConsole.Components
@using RazorConsole.Core.Renderables
@using Spectre.Console

<Box Border="BoxBorder.Rounded" Padding="new (1)">
    <Rows>
        <Markup Content="@($"Current count {count}")" Foreground="@Color.Green" />
        <Newline />
        <TextButton Content="Increment" OnClick="() => count++" FocusedColor="@Color.Blue" />
    </Rows>
</Box>

@code {
    private int count;
}
```

Host it in `Program.cs`:

```csharp
using HelloRazorConsole;
using Microsoft.Extensions.Hosting;
using RazorConsole.Core;

await Host.CreateDefaultBuilder(args)
    .UseRazorConsole<Counter>()
    .Build()
    .RunAsync();
```

Then `dotnet run`. Press <kbd>Tab</kbd> to move focus, <kbd>Enter</kbd> or a mouse click to press the button, and <kbd>Ctrl</kbd>+<kbd>C</kbd> to exit.

The [interactive tutorial](https://razorconsole.com/docs/tutorial/) builds on this step by step, with a live browser preview of every chapter. To write an app while it runs, with hot reload and a workbench in the browser, follow [Develop with `razorconsole dev`](https://razorconsole.com/docs/tutorial/razorconsole-dev/); it has a video.

## Packages

| Package | What it is |
| --- | --- |
| [`RazorConsole.Core`](https://www.nuget.org/packages/RazorConsole.Core) | The renderer, layout engine and built-in components. |
| [`RazorConsole.Testing`](https://www.nuget.org/packages/RazorConsole.Testing) | `HeadlessTerminal` for in-process component tests and `PtyTerminal` for end-to-end tests in a real pseudoterminal. |
| [`RazorConsole.Cli`](https://www.nuget.org/packages/RazorConsole.Cli) | The `razorconsole` tool: start an app in a pseudoterminal, send keys and clicks, wait for the screen, read the component tree and take screenshots. `razorconsole dev` runs your app with hot reload and shows it in a browser workbench. It also runs as an MCP server (`razorconsole mcp`). |

## Built-in components

| Category | Components |
| --- | --- |
| Layout | `Box`, `Flex`, `Rows`, `Columns`, `Grid`, `Align`, `Padder`, `FlexBox` |
| Input | `TextButton`, `TextInput`, `TextArea`, `Select` |
| Display | `Markup`, `Markdown`, `Panel`, `Border`, `Table`, `Figlet`, `SyntaxHighlighter`, `BarChart`, `BreakdownChart`, `StepChart`, `SpectreCanvas`, `ModalWindow` |
| Utilities | `Spinner`, `Newline`, `LayoutDiagnostics` |

Plain HTML elements such as `<div>`, `<p>`, `<ul>` and `<table>` render too. Browse the components with live examples on the [components page](https://razorconsole.com/components/), or read the [built-in components guide](https://razorconsole.com/docs/built-in-components/).

## Documentation

| Topic | Guides |
| --- | --- |
| Layout | [Widget layout](https://razorconsole.com/docs/widget-layout/) · [Scrolling](https://razorconsole.com/docs/scrolling/) · [Z-index and overlays](https://razorconsole.com/docs/zindex/) |
| Input | [Keyboard events](https://razorconsole.com/docs/keyboard-events/) · [Focus management](https://razorconsole.com/docs/focus-management/) |
| App structure | [Routing](https://razorconsole.com/docs/cli-routing/) · [Alternate screen buffer](https://razorconsole.com/docs/alternate-screen-buffer/) · [Hot reload](https://razorconsole.com/docs/hot-reload/) · [`razorconsole dev`](https://razorconsole.com/docs/cli/#developing-an-app) |
| Extending | [Custom translators](https://razorconsole.com/docs/custom-translators/) · [Terminal backends](https://razorconsole.com/docs/terminal-backends/) · [VDOM debugging](https://razorconsole.com/docs/vdom-debugging/) |
| Shipping | [Testing](https://razorconsole.com/docs/testing/) · [Command-line tool](https://razorconsole.com/docs/cli/) · [Native AOT](https://razorconsole.com/docs/native-aot/) |
| AI agents | [Develop with an AI agent](https://razorconsole.com/docs/develop-with-an-agent/) · [Agent plugin](plugins/razorconsole/README.md) · [llms.txt](https://razorconsole.com/llms.txt) |

Design notes for contributors live in [`design-doc/`](design-doc/).

## Testing your app

```csharp
await using var terminal = await HeadlessTerminal.StartAsync<Counter>(width: 40, height: 8);

await terminal.SendKeyAsync(ConsoleKey.Enter, '\r');
await terminal.WaitUntilAsync(frame => frame.ScreenText.Contains("Current count 1"));
```

`HeadlessTerminal` runs a component in memory; `PtyTerminal` runs your built app in a real pseudoterminal on Windows, Linux and macOS. See the [testing guide](https://razorconsole.com/docs/testing/).

To drive an app from a shell, a CI job or an AI agent, install the CLI:

```bash
dotnet tool install --global RazorConsole.Cli --prerelease
razorconsole doctor
```

## Apps and examples

The official apps in [`gallery/`](gallery/) are published as Native AOT executables; see the [gallery](https://razorconsole.com/gallery/).

| App | Description |
| --- | --- |
| [Component Gallery](gallery/RazorConsole.Gallery/) | Every built-in component with live examples. |
| [Htop](gallery/RazorConsole.Htop/) | An htop-style, mouse-aware process manager. |
| [Snake](gallery/RazorConsole.Snake/) | A real-time terminal game with keyboard and mouse controls. |
| [Tank Battle](gallery/RazorConsole.TankBattle/) | A tank battle through a procedurally generated maze. |

Install the Component Gallery without the .NET SDK:

```bash
# macOS and Linux
curl -fsSL https://raw.githubusercontent.com/RazorConsole/RazorConsole/main/scripts/install-razor-console-app.sh | sh -s -- --app Gallery
```

```powershell
# Windows PowerShell
& ([scriptblock]::Create((irm https://raw.githubusercontent.com/RazorConsole/RazorConsole/main/scripts/install-razor-console-app.ps1))) -App Gallery
```

Then run `razorconsole-gallery`. Add `--channel nightly` (`-Channel Nightly` on Windows) for the latest build from `main`. The [Component Gallery guide](https://razorconsole.com/docs/component-gallery/) covers manual downloads and checksums.

<p align="center">
  <img src="./assets/gallery.png" alt="The RazorConsole Component Gallery showing the syntax highlighter" width="800" />
</p>

Smaller samples live in [`examples/`](examples/), including [Counter](examples/Counter/), [Login Form](examples/LoginForm/), [File Explorer](examples/FileExplorer/), [Multipage App](examples/MultipageApp/) (routing), [LLM Agent TUI](examples/LLMAgentTUI/) (a chat interface on Microsoft.Extensions.AI) and [Custom Terminal](examples/CustomTerminal/) (a terminal backend of its own).

## Showcase

Projects built with RazorConsole:

- [Waves](https://github.com/Skuzzle-UK/Waves): a GitHub Game Off 2025 entry.
- [MandoCode](https://github.com/DevMando/MandoCode): a CLI coding agent powered by Ollama and Semantic Kernel.
- [azure-servicebus-console](https://github.com/zidad/azure-servicebus-console): a terminal browser for Azure Service Bus namespaces, queues, topics and messages.

Built something? Open a PR to add it here, or see more on the [showcase page](https://razorconsole.com/showcase/).

## Contributing

Contributions are welcome; read the [contributing guidelines](CONTRIBUTING.md) first. In short:

- The repository pins a preview .NET SDK in [`global.json`](global.json). Install it before building.
- Large media files are stored with [Git LFS](https://git-lfs.github.io/). Run `git lfs install` before cloning.
- Build and test with `dotnet test RazorConsole.slnx` from the repository root. Coverage is reported to [Codecov](https://codecov.io/gh/RazorConsole/RazorConsole).

## Community and support

- Chat with the community on [Discord](https://discord.gg/DphHAnJxCM).
- Report bugs and request features in [GitHub Issues](https://github.com/RazorConsole/RazorConsole/issues).

## License

RazorConsole is distributed under the MIT License. See [`LICENSE`](LICENSE).
