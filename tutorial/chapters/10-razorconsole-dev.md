# Chapter 10 · Develop with razorconsole dev

Write a small todo app while it runs. `razorconsole dev` builds the app, starts it and applies each change when you save the file. The workbench shows the running app in the browser, next to a view of what is inside it.

![Building a todo app with razorconsole dev and the workbench, in 94 seconds](/videos/razorconsole-dev.mp4)

The video shows the same app being built. The steps below are the ones to type yourself.

## Learning objectives

- start an app with hot reload and open it in the workbench;
- change the running app without losing its state;
- find and fix a compiler error while the app keeps running; and
- use one app from the terminal and the browser at the same time.

## What you need

You need the [.NET SDK](https://dotnet.microsoft.com/download), version 8 or newer, and the `razorconsole` command-line tool:

```bash
dotnet tool install --global RazorConsole.Cli --prerelease
razorconsole doctor
```

Hot reload in `razorconsole dev` needs version 1.0.0 of the tool and of `RazorConsole.Core`. Until it is released, `--prerelease` installs a preview of it, here and in step 1.

`doctor` checks that a session can start on your machine. If a check fails, see the [Command-Line Tool guide](/blog/cli/#doctor).

You do not need the earlier chapters. [Chapter 1](/docs/tutorial/hello-world) explains how a component becomes a terminal screen, if you want to start there.

## 1. Create the project

```bash
dotnet new console -n Todo
cd Todo
dotnet add package RazorConsole.Core --prerelease
```

Razor files need the Razor SDK. In `Todo.csproj`, change the first line and keep the rest:

```xml
<Project Sdk="Microsoft.NET.Sdk.Razor">
```

Replace `Program.cs` with this. It starts the app with a component named `App`, and turns on the mouse:

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RazorConsole.Core;
using Todo;

await Host.CreateDefaultBuilder(args)
    .UseRazorConsole<App>(app => app.ConfigureServices(services =>
        services.Configure<ConsoleAppOptions>(options =>
            options.ConsoleLiveDisplayOptions.EnableMouseEvents = true)))
    .Build()
    .RunAsync();
```

Then add the component, `App.razor`:

```razor
@using Microsoft.AspNetCore.Components.Web
@using RazorConsole.Components
@using Spectre.Console

<Panel Title="Todo" BorderColor="@Color.MediumPurple1" Width="56">
    <Markup Content="Hello, RazorConsole!" />
</Panel>

@code {
    private class Item { public string Title = ""; public bool Done; }

    private readonly List<Item> _items = [];
    private string? _text;
}
```

The list and the text are not used yet. They are here from the start because [hot reload does not set the initial value of a new field](/blog/hot-reload/#new-fields) in a component that is already on the screen.

## 2. Start it

```bash
razorconsole dev --open
```

The terminal shows the dev console: whether the app runs, the address of the workbench, and a log. `--open` opens the workbench in your browser, where the app says "Hello, RazorConsole!".

Leave `dev` running for the rest of the tutorial, and put the editor and the browser side by side. In the workbench you can drag the bar between the terminal and the panels, and click the size in the terminal's title bar to give the app more or fewer columns and rows.

## 3. Add a text box and a list

Replace the `Markup` line with a text box and one button per item:

```razor
<Panel Title="Todo" BorderColor="@Color.MediumPurple1" Width="56">
    <TextInput Value="@_text" ValueChanged="@(v => _text = v)"
               OnSubmit="Add" Placeholder="What needs doing?" />
    @foreach (var item in _items)
    {
        <TextButton Content="@item.Title" />
    }
</Panel>
```

Add the method to the `@code` block, after the fields:

```csharp
    private void Add()
    {
        if (string.IsNullOrWhiteSpace(_text))
        {
            return;
        }

        _items.Add(new Item { Title = _text });
        _text = "";
    }
```

Save the file. The log shows the change and how long it took to apply, and the text box appears in the workbench without a restart.

Now use the app there: click the text box, type `Buy milk` and press `Enter`. The item appears below, and the text box is empty for the next one.

## 4. Mark items as done

Give each button a mark and a click handler, and count the finished items below the list:

```razor
    @foreach (var item in _items)
    {
        <TextButton Content="@((item.Done ? "✓ " : "○ ") + item.Title)"
                    OnClick="@(() => item.Done = !item.Done)" />
    }
    <Markup Content="@($"{_items.Count(i => i.Done)} of {_items.Count} done")"
            Foreground="@Color.Green" />
```

Save. "Buy milk" is still there, now with a mark in front: hot reload changed the code of the running app and kept its state. Click the item and the count becomes `1 of 1 done`.

## 5. Make a mistake

Change `_items.Count(` to `_item.Count(` in the last line and save. The app keeps running with the previous code, and the log has the compiler's message:

```text
does not compile; the app still runs the previous code
App.razor(…): error CS0103: The name '_item' does not exist in the current context
```

Fix the name and save again. The change is applied, and your items are still in the list.

Some changes cannot be applied to a running app, such as another type for a field. `dev` then restarts the app by itself. The items are gone, but the page in the browser stays the same. To restart it yourself, press `r` in the dev console.

## 6. Look inside

The panels on the right of the workbench show what the app is made of:

- **Elements** lists what a user can act on: the text box and one button per item. Point at one to see it on the screen.
- **Tree** shows the components.
- **Events** lists every key and click the app received.

The [Workbench section](/blog/cli/#workbench) describes all of them.

## 7. Use it in the terminal

It is a terminal app, so use it in one. Press `v` in the dev console: the app takes over the terminal. Keep the browser visible, and type another item. It appears in both places. Click it in the browser, and the terminal shows the mark.

This works because there is one running app. The terminal and the browser show the same screen, and both send it keys and clicks.

Press `Ctrl+]` to return to the dev console, and `q` to stop the app and quit.

## The finished component

```razor
@using Microsoft.AspNetCore.Components.Web
@using RazorConsole.Components
@using Spectre.Console

<Panel Title="Todo" BorderColor="@Color.MediumPurple1" Width="56">
    <TextInput Value="@_text" ValueChanged="@(v => _text = v)"
               OnSubmit="Add" Placeholder="What needs doing?" />
    @foreach (var item in _items)
    {
        <TextButton Content="@((item.Done ? "✓ " : "○ ") + item.Title)"
                    OnClick="@(() => item.Done = !item.Done)" />
    }
    <Markup Content="@($"{_items.Count(i => i.Done)} of {_items.Count} done")"
            Foreground="@Color.Green" />
</Panel>

@code {
    private class Item { public string Title = ""; public bool Done; }

    private readonly List<Item> _items = [];
    private string? _text;

    private void Add()
    {
        if (string.IsNullOrWhiteSpace(_text))
        {
            return;
        }

        _items.Add(new Item { Title = _text });
        _text = "";
    }
}
```

Start it without the tool with `dotnet run`.

## Next steps

- [Developing an app](/blog/cli/#developing-an-app): all keys and options of `razorconsole dev`.
- [Hot Reload](/blog/hot-reload/): what is applied to a running app, and what needs a restart.
- [Built-in Components](/blog/built-in-components/): tables, menus, charts and more to build with.
- [Develop with an AI agent](/blog/develop-with-an-agent/): let a coding agent use the same running app.

[← Chapter 9 · Complete App](/docs/tutorial/complete-app)
