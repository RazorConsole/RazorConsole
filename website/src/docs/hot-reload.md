### Hot Reload Support

Build, tweak, and iterate without leaving your running console app.

RazorConsole supports hot reload via its metadata update handler, so UI changes show at once and the app keeps its state.

#### With the RazorConsole CLI

`razorconsole dev` from the [command-line tool](/blog/cli/#developing-an-app) runs your project with hot reload:

```shell
cd MyApp
razorconsole dev --open
```

This needs version 1.0.0 or newer of the tool and of `RazorConsole.Core`, or a current preview of it. An app on an older version restarts on each change instead.

1. Press `v` to use the app in this terminal (`Ctrl+]` returns), or use it in the browser page that `--open` opens.
2. Change a Razor component and save the file.
3. The running app updates.

Compiler errors, updates and the errors the app caught are in a log next to the app instead of on its screen. See [Hot reload in dev](/blog/cli/#hot-reload-in-dev) for what happens with a change that cannot be applied, and [Chapter 10 of the tutorial](/docs/tutorial/razorconsole-dev/) for a walkthrough with a video.

#### With dotnet watch

```shell
dotnet watch run
```

`dotnet watch` prints its messages to the terminal the app draws on, and it reads the keyboard as well, so an app may not get your keys.

#### New fields

Hot reload changes the code of a component that is already on the screen, but does not create it again. A field you add to it does not get its initial value: `private int _step = 5;` is `0`, and `private readonly List<string> _items = [];` is `null`, so using `_items` in the markup right away ends the app with a `NullReferenceException`. .NET works this way in every kind of app.

Restart the app after you add such a field: press `r` in `razorconsole dev`, or `Ctrl+R` in `dotnet watch`.

> **Tip:** Hot reload shines for component tweaks. Certain structural changes still need a restart.
