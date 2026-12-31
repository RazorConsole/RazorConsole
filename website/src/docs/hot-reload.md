### Hot Reload Support

Build, tweak, and iterate without leaving your running console app.

RazorConsole supports hot reload via its metadata update handler, so UI changes show at once and the app keeps its state.

#### With the RazorConsole CLI

`razorconsole dev` from the [command-line tool](/blog/cli/#developing-an-app) runs your project with hot reload:

```shell
cd MyApp
razorconsole dev --open
```

1. Press `v` to use the app in this terminal (`Ctrl+]` returns), or use it in the browser page that `--open` opens.
2. Change a Razor component and save the file.
3. The running app updates.

Compiler errors, updates and the errors the app caught are in a log next to the app instead of on its screen. See [Hot reload in dev](/blog/cli/#hot-reload-in-dev) for what happens with a change that cannot be applied.

#### With dotnet watch

```shell
dotnet watch run
```

`dotnet watch` prints its messages to the terminal the app draws on, and it reads the keyboard as well, so an app may not get your keys.

> **Tip:** Hot reload shines for component tweaks. Certain structural changes still need a restart.
