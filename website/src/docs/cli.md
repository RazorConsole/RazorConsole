# Command-Line Tool

`razorconsole` starts a console app in a pseudoterminal, presses keys and clicks, waits for the screen to reach a state, and reads the app's component tree, focus, route, errors and logs. Every result can be JSON with a fixed set of exit codes, so shell scripts, CI jobs and AI agents can drive an app without a human at the terminal.

```bash
dotnet tool install --global RazorConsole.Cli --prerelease
razorconsole doctor
```

The tool needs .NET 8 or newer. Sessions run in a real pseudoterminal: ConPTY on Windows 10 version 1809 or later, a POSIX PTY on Linux and macOS. `doctor` checks that all of this works on your machine.

### Native AOT

The Native AOT build starts without a .NET runtime of its own (the apps it runs with `--project` or `--dll` still need .NET). One command installs it from the latest [GitHub release](https://github.com/RazorConsole/RazorConsole/releases), after checking its SHA-256 checksum. It picks x64 or arm64 for your machine.

macOS and Linux (installs to `~/.local/share/razorconsole` and links `~/.local/bin/razorconsole`):

```bash
curl -fsSL https://raw.githubusercontent.com/RazorConsole/RazorConsole/main/scripts/install-razor-console-app.sh | sh -s -- --app Cli
```

Windows PowerShell (installs to `%LOCALAPPDATA%\RazorConsole\Cli` and adds it to your user `PATH`):

```powershell
& ([scriptblock]::Create((irm https://raw.githubusercontent.com/RazorConsole/RazorConsole/main/scripts/install-razor-console-app.ps1))) -App Cli
```

Open a new terminal and run `razorconsole doctor`. Add `--channel nightly` (`-Channel Nightly` on Windows) for the latest nightly build. You can also download `razorconsole-<version>-<platform>-<arch>.zip` (Windows) or `.tar.gz` (Linux and macOS) from the release and unpack it anywhere.

## The loop

```bash
razorconsole start demo --project ./MyApp          # build, run, wait for the first frame
razorconsole wait --text "Welcome"                 # wait for the screen
razorconsole tree --depth 2                        # the component tree
razorconsole click --element hook:save             # a real mouse click on that element
razorconsole assert --text "clicked: 1"            # exit 1 if it does not hold
razorconsole screen                                # what the terminal shows
razorconsole stop                                  # Ctrl+C, then kill
```

`start` makes the new session the current one, so the later commands need no session name. Pass `-s <name>` (or set `RAZORCONSOLE_SESSION`) to address another one; scripts that run in parallel should always pass it.

Start the app with `--project <dir>` (builds it first), `--dll <path>` (runs it with `dotnet`) or `--exe <path>`. Everything after `--` goes to the app. The terminal is 120x40 unless you pass `--width` and `--height`, and `--env NAME=value` sets an environment variable for the app.

A project that targets several frameworks (net8.0 to net11.0, like the Gallery) needs one to run. `--framework <tfm>` picks it, for example `--project ./MyApp --framework net9.0`; it is passed to both `dotnet build` and `dotnet run`, and it is a usage error with `--dll` or `--exe`. Without it the tool takes the highest target framework that has an installed .NET runtime, and says which one: `start` prints it (`started demo (pid 26444, 120x40, running, net10.0, …)`) and `--json` has it as `framework`. If none of the project's frameworks can run, `start` fails with exit code 2 and lists the project's frameworks and the installed runtimes. `dotnet run` would otherwise show an interactive "select the target framework" prompt inside the terminal, so the tool always passes the framework explicitly. Only the selected framework is built.

`--configuration <name>` picks the build configuration (Debug when omitted), for example `--project ./MyApp --configuration Release` to reuse an existing Release build. It is passed to both `dotnet build` and `dotnet run`, and it is a usage error with `--dll` or `--exe`. `start` reports it next to the framework (`…, running, net10.0, Release, …`) and `--json` has it as `configuration`. The build runs in the session host, so set build-related environment variables where the host starts, not on the `start` command.

`dotnet` is the first one on the `PATH` of the session host (`PATHEXT` on Windows), invoked as it is, so a version manager's shim (mise, asdf) stays in charge of the SDK; only without one does the host try `DOTNET_HOST_PATH`, `DOTNET_ROOT` and the default install location. The build, the framework query and `dotnet run` run in the project's directory, so `global.json` and a directory-based version manager pick the same SDK as `dotnet build` there. That directory is also the app's working directory unless you pass `--cwd`. Output of `dotnet` is read as UTF-8.

Text output is UTF-8, whatever the console's code page is, so the box corners, `●` and arrows of `screen` come through when you pipe the output to another program. `--json` output is ASCII-escaped and does not depend on it.

```text
$ razorconsole start demo --dll ./bin/Debug/net10.0/MyApp.dll
started demo (pid 26444, 120x40, running, app layer not_connected_yet) dotnet ./bin/Debug/net10.0/MyApp.dll
$ razorconsole wait --text "App layer view"
the screen to contain "App layer view": met after 3 ms
$ razorconsole find hook:save
div#2e84994b6a9e496c99af8b6cf8ec50fb focus=save @0,3 6x1
$ razorconsole click --element hook:save
clicked (2,3)
$ razorconsole assert --text "clicked: 1"
assertion passed: the screen to contain "clicked: 1"
```

## Developing an app

`razorconsole dev` is for you at the keyboard. It builds the project in the current directory, runs it in a session, and updates the running app when you save a file:

```bash
cd MyApp
razorconsole dev --open
```

New to it? [Chapter 10 of the tutorial](/docs/tutorial/razorconsole-dev/) builds a small app with it, step by step and with a video.

The terminal shows the dev console instead of the app: whether the app runs, the address of its page in the [workbench](#workbench), and a log of builds, compiler errors, changed files, updates, restarts, and the errors the app caught. The app itself is on that page (`--open` opens it) or, after `v`, in this terminal; every other command and an agent can use its session, which has the project's name in lower case unless you pass `-s`.

| Key | |
| --- | --- |
| `v` | Show the app in this terminal; `Ctrl+]` returns. |
| `o` | Open the workbench in the browser. |
| `r` | Build and restart now. |
| `c` | Clear the log. |
| `↑` `↓` `PgUp` `PgDn` `Home` `End`, wheel | Scroll the log. |
| `q`, `Ctrl+C` | Quit, and stop the app. |

- **`v` gives the app the whole terminal**: all keys, `Ctrl+C` included, and the mouse go to it. `Ctrl+]` brings the dev console back; press it twice to send it to the app, or pick another key with `--escape-key Ctrl+T`. When the app exits or crashes, the dev console returns by itself and says why. An update keeps the app on the screen.
- When the app exits or crashes, the log has its exit code. It starts again on the next change or with `r`.
- `--project`, `--dll`, `--exe`, `--framework`, `--configuration`, `--env`, `--cwd` and the arguments after `--` work as they do for `start`. With `--dll` or `--exe` nothing is built: the app restarts when that file changes.
- The app's terminal has the size of yours and follows it, unless you pass `--width` or `--height`; those do not apply while `v` shows it here.
- `--keep` leaves the app running in its session when you quit. Stopping the session from elsewhere ends `dev` too.

`dev` needs an interactive terminal; scripts and agents use `start`.

### Hot reload in dev

`dev` runs a project under `dotnet watch`, which changes the code of the running app. The app needs `RazorConsole.Core` 1.0.0 or newer, or a current preview of it. The counter keeps its count and the page you are on stays open; the log says `applied in 219ms`.

- **A change that cannot be applied**, such as a new base class, restarts the app. `dev` does that by itself; the app's state is lost, and the session's name, its page and a running recording stay.
- **A change that does not compile** leaves the app running with the previous code. The log has the errors, and the next change that compiles is applied.
- **The app does not use the console.** Its screen, keys, mouse and size go through its diagnostics endpoint, so what it prints with `Console.Write` appears in the log and not on its screen. For the same reason copying to the clipboard from the app does nothing, and `frames` and `diff` fail with `terminal_layer_unavailable`.
- **Without hot reload, the app restarts on each change instead**: a Release build, an app on `RazorConsole.Core` 0.7.0 or older, and one whose endpoint is [turned off](#when-the-endpoint-exists). The first is known at once; for the others the log says why, after 15 seconds at most. The app then has a real pseudoterminal, and a build that fails leaves it alone, except on Windows, where the files of a running program are locked and it stops before each build.
- `--no-watch` ignores changes: the app has a real pseudoterminal, and `r` builds and restarts it.

## Two layers

The tool works at two levels, and says which one a command needs:

| Layer | What it gives | Works with |
| --- | --- | --- |
| Terminal | `start`, `stop`, `restart`, `resize`, `keys`, `type`, `paste`, `raw`, `mouse`, `screen`, `frames`, `diff`, `output`, `wait --text`, `--regex`, `--gone`, `--idle`, `--exit` | Any program that runs in a terminal |
| App | `tree`, `find`, `elements`, `inspect`, `inspect-at`, `focus`, `route`, `errors`, `logs`, `events`, `stats`, `click --element`, `keys --element`, `wait --element`, `--focus`, `--route`, and the matching `assert` conditions | A RazorConsole app with its diagnostics endpoint on |

If the app layer is not there, an app command fails with exit 4 and `app_layer_unavailable`; the terminal commands keep working. The `reason` in the error data says why:

| `reason` | Meaning |
| --- | --- |
| `not_connected_yet` | The app has not registered its endpoint yet. Commands wait for it within `--timeout` until the app has drawn its first frame and two more seconds have passed. |
| `not_rendered_yet` | The app registered its endpoint but has not rendered its first frame. `tree`, `find`, `inspect`, `inspect-at`, `focus` and the element commands wait for it within `--timeout`, and fail with this reason instead of answering with an empty tree. An app that renders nothing after its first frame still gets an empty tree. |
| `disabled` | The app drew a frame and registered nothing. It is not a RazorConsole app, it is a Release or Production build, or diagnostics are turned off. |
| `incompatible_protocol` | The app speaks another version of the diagnostics protocol than this tool. |
| `attached` | A terminal command on an attached session, which has no terminal to use (see [Attaching](#attaching-to-a-running-app)). |

### When the endpoint exists

A RazorConsole app registers its diagnostics endpoint when its host environment is `Development` **or** its entry assembly is a Debug build. Release and Production builds never register it, and there is no switch to force it on.

To turn it off in a Development or Debug app:

```csharp
builder.UseRazorConsole<App>(configure: config =>
{
    config.Services.Configure<ConsoleAppOptions>(options =>
        options.Diagnostics = RazorConsoleDiagnostics.Disabled);
});
```

or set `RAZORCONSOLE_DIAGNOSTICS=0` (`false`, `off` and `disabled` also work). The endpoint listens on a named pipe (Windows) or a Unix domain socket that only your user can open, serves at most four connections at a time, and writes a small discovery file so the tool can find the app.

Clicking needs the app to turn on mouse events (`options.ConsoleLiveDisplayOptions.EnableMouseEvents = true`). Without it, press keys instead.

Input commands never wait for an `async` event handler to finish. In a PTY session they return once the input is written to the terminal; in an [attached](#attaching-to-a-running-app) session they return once the app's handlers for that input have started. Either way, a click that starts long-running work returns right away, and a later click on a Cancel button reaches the app while that work is still running, the same as with real keys and clicks. Follow an input command with `wait --text` (or `--idle`) for the state you expect.

## Sessions and the host

The first command that needs one starts a background **session host**: the same `razorconsole` executable, started as a hidden `__host` verb. The host owns the pseudoterminals, so a session outlives the command that started it. It exits by itself ten minutes after the last session and client are gone. `razorconsole host status` shows it; `razorconsole host stop` stops it and every session in it, which ends the apps it started.

| | |
| --- | --- |
| `RAZORCONSOLE_CLI_HOME` | The directory for the host's files (lock, socket, discovery files, and `host.log`, where the host records an unexpected failure that ended it or a client connection; it is capped at 1 MiB and the previous one is kept as `host.log.1`). Default: `%LOCALAPPDATA%\RazorConsole\cli` on Windows, `$TMPDIR/razorconsole` on macOS, `$XDG_RUNTIME_DIR/razorconsole` or `~/.cache/razorconsole/run` on Linux. Use a private one per CI job. |
| `RAZORCONSOLE_SESSION` | The session to use when `-s` is not given. |

`list` shows the sessions, `use <name>` changes the current one, `restart` stops a session and starts it again with the same options, and `resize <cols> <rows>` resizes its terminal.

### Workbench

The session host also serves the workbench, a page that shows its sessions live. `start` and `attach` print its address, opened at that session; `list`, `host status` and the `ui` field of their `--json` output have it too:

```text
$ razorconsole start demo --project ./MyApp
started demo (pid 26444, 120x40, running, net10.0, Debug, app layer connected) dotnet run --no-build --project ./MyApp …
dev UI: http://127.0.0.1:52011/?t=6f0c…#demo
```

The left side lists the sessions. The middle shows the terminal of the selected one as it changes: click and type in it to use the app. You, the command line and an agent then drive the same session. The panels on the right look into the app:

| Panel | Shows |
| --- | --- |
| Elements | What a user can act on, with a selector for each. Point at one to see it on the screen. |
| Tree | The component tree. |
| Events | The keys, text and mouse input the app received. |
| Logs | The app's log and the errors it caught. |
| Frames | How often the app rendered and drew. |
| Screenshot | The screen as an image. |

- **Size**: the terminal is scaled to the page, which does not change the app. To give the app another number of columns and rows, click the size in the terminal's title bar: fit it to the window, pick a common size, or type one. `resize` does the same. An attached app keeps the size of its own terminal. Drag the bar between the terminal and the panels to divide the page.
- **Copy**: select text by dragging, with Shift held if the app uses the mouse, and press `Ctrl+Shift+C`. On Windows `Ctrl+C` copies too while text is selected, and on macOS use `Cmd+C`. Otherwise `Ctrl+C` goes to the app.
- **Restart** and **Stop** do what the commands do; an attached app has **Detach** instead, which leaves it running. When an app has exited, the page shows its exit code, its last errors and the end of its output.
- The button at the top right switches between the system's theme, light and dark.
- All projects share one session host, so the page lists the sessions of all of them. Set `RAZORCONSOLE_CLI_HOME` to another directory to keep one apart.

The page also lists the other running apps that have diagnostics enabled, such as one started with `dotnet run` or from an IDE. Click one to [attach](#attaching-to-a-running-app) to it: the page then shows its screen live as well, and takes clicks and keys for it, while the app keeps running in its own terminal. The screen is what RazorConsole draws; what the app writes to the console itself is not in it. An app on `RazorConsole.Core` 0.7.0 or older cannot report its screen, so its session has the panels only. A panel that the app's version does not support yet, such as Elements or Events, says so, and the page then starts on Tree.

Anyone who can open the page can type into your apps. It is therefore served on the loopback interface only, on a random port, and each session host makes a new random token, which is part of the address. Requests without the token, or that come through another host name or from another site's page, are refused. A page can attach to running apps, but it cannot start programs or stop the host. Treat the address like a password, and pass `--no-ui` to `start` or `attach` to keep that command from starting the server, for example in CI. A new session host has a new address; `razorconsole host status` prints it.

### Attaching to a running app

`razorconsole attach <pid>` connects to a RazorConsole app that was started some other way (a debugger, `dotnet run` in another terminal) through its diagnostics endpoint. `razorconsole apps` lists the apps it can reach, the newest first, with their process ID, name, start time, session and directory:

```text
$ razorconsole apps
26444 MyApp (started 2026-01-15 09:30:12) /home/me/MyApp
$ razorconsole attach 26444
```

An app that has a session already, whether `start` runs it or `attach` found it, shows the name of that session. `does not answer` means that the app is stuck, has too many clients, or uses a version of RazorConsole that this tool cannot talk to.

The [workbench](#workbench) shows the screen of an attached app live. For the commands, an attached session has the app layer only:

- `screen` shows the renderer's canvas (`"source":"renderer"` in JSON), not a terminal screen, and not what the app wrote to the console itself.
- `keys`, `click` and the other input commands go through the endpoint's input queue.
- `restart`, `resize`, `output`, `frames` and `diff` need a terminal, so they fail with `terminal_layer_unavailable` and the reason `attached`.
- `detach` drops the session and the app keeps running. It works for attached sessions only; an app that the session host started ends with `stop`. `host stop` never ends an attached app.

## Commands

| Command | What it does |
| --- | --- |
| `dev` | [Develop an app](#developing-an-app): run it, and update it while it runs when files change. |
| `start [name]`, `stop`, `restart`, `list`, `use`, `resize` | Manage PTY sessions. |
| `apps`, `attach <pid>`, `detach` | List the running apps with diagnostics enabled; [attach](#attaching-to-a-running-app) to one, or drop the session. |
| `keys`, `type`, `paste`, `raw` | Send keys (`Tab`, `Enter`, `Ctrl+C`, `Shift+Tab`, `F5`, `a`), text, a paste, or raw terminal input. `keys --element <selector>` focuses that element first. |
| `click`, `mouse` | Click a cell (`click 10 4`), text (`--text`, `--nth`) or an element (`--element`); send one mouse event. Clicks are real mouse input. |
| `screen`, `frames`, `diff`, `output` | Read the terminal: `--format text\|ansi\|json\|svg\|png` (`svg` and `png` are images of the screen; `-o file` writes one to a file, and `png` needs it), `--region x,y,w,h`; recent frames and what changed; the raw output with byte offsets for `--since`. |
| `record start`, `record stop`, `record save`, `record render` | Record a session (not an attached one) as an asciinema file ([asciicast v3](https://docs.asciinema.org/manual/asciicast/v3/)), a GIF or an MP4; see [Recordings](#recordings). |
| `tree`, `find`, `inspect`, `inspect-at` | Read the component tree, find elements, inspect one, or see what is at a screen cell. |
| `elements` | List the elements a user can act on (they handle events or can take focus), each with a selector that matches only it, its text, the rectangle on screen and its events. `*` marks the focused one. `--visible` leaves out the ones that are scrolled out or not laid out. |
| `focus`, `route` | Show or change focus and the current route. `focus --set\|--next\|--prev` and `route --go` change the app's state directly; to press the key, use `keys Tab`. |
| `errors`, `logs`, `stats` | The errors the app caught, its log entries (`--level`, `--category`), and the app's statistics: the pipeline, the number of frames delivered to observers (frames the renderer built but replaced before delivery are not counted), the frames written to the terminal, how many layouts ran, the latest frame and the uptime. `--follow` streams new entries. |
| `events` | The keys, text and mouse events the app received (the last 500), with the focused element, the frame on screen, and the source: `terminal`, `browser` or `agent`. Input that a PTY session sends goes through the terminal, so it is `terminal` too; for an attached app, `browser` is input from the workbench and `agent` input from the commands. Mouse moves are not recorded. The log holds what was typed, passwords included. `--follow` streams new entries. |
| `wait`, `assert` | Wait for a condition up to `--timeout` (default 10s), or check it now and exit 1 if it does not hold. `assert --not` inverts it. |
| `doctor`, `host` | Check the setup; manage the background host. `host status` prints the address of the [workbench](#workbench). |
| `mcp` | Serve these commands to an AI agent as an [MCP server](#mcp-server) over stdio. |

`wait` and `assert` take one condition: `--text`, `--regex` (a .NET regex matched against each line), `--gone`, `--idle <duration>`, `--exit`, `--element <selector>`, `--focus <key>` or `--route <uri>`. A route is given as the path (`textinput` or `/textinput`) or as the full URI that `route` prints (`app:///textinput`); all three name the same route. A value with a scheme is compared with the full URI, any other value with the base-relative path, and a query string and fragment must match too.

### Recordings

`record start` and `record stop` record what happens between them; `record save --last 30s` writes the last stretch (at most 10 minutes) of a session without having started one, and can begin up to 2 s earlier. `-o file` sets the file; without it the host writes to its recordings directory. A recording starts from the screen as it was and replays to the screen the session shows.

`--format gif` or `--format mp4` on `stop` and `save` (or an `-o` file with that extension) draws the recording as an animation. The `.cast` stays in the recordings directory, and the result names both files. `record render demo.cast -o demo.gif` draws any asciicast file of version 2 or 3, without a session.

```bash
razorconsole record start
razorconsole keys Tab Enter
razorconsole record stop -o demo.gif
razorconsole record render demo.cast -o demo.mp4 --speed 2 --font-size 20
```

GIF needs nothing else. MP4 needs [ffmpeg](https://ffmpeg.org/download.html): the one named by `--ffmpeg`, else by `RAZORCONSOLE_FFMPEG`, else the first on the `PATH`. Without it the command fails with `ffmpeg_not_found` before the recording is stopped.

| Option | Meaning |
| --- | --- |
| `--speed <factor>` | Play faster or slower, 0.1 to 100. Default 1. |
| `--idle-limit <duration>` | Cut pauses longer than this. Default: the file's `idle_time_limit`, else 5s. |
| `--fps <n>` | At most this many frames a second, 1 to 50. Default 30. |
| `--last-frame <duration>` | How long the last frame stays. Default 3s. |
| `--font-size <pixels>` | 8 to 72. Default 15, a cell of 9x18 pixels. |
| `--font <file.ttf>`, `--bold-font <file.ttf>` | Your own TrueType font, used before the embedded ones. CFF (`.otf`) fonts and collections (`.ttc`) are not supported. |

Images and animations are drawn by the tool itself with embedded fonts: JetBrains Mono, DejaVu Sans Mono for more symbols, Symbols Nerd Font Mono for icons and Powerline, and [Twemoji](https://github.com/twitter/twemoji) (CC BY 4.0) for color emoji. A sequence of emoji, such as a flag or a family, shows as its first one. Characters none of the fonts has, such as CJK, show as outlined boxes.

### Selectors

`tree`, `find`, `inspect` and `--element` take `<kind>:<value>`:

| Selector | Matches |
| --- | --- |
| `hook:<name>` | The element with `data-vnode-hook="<name>"`. The most stable choice: add the attribute to what you want to drive. |
| `focus:<key>` | The element with this focus key: its `@key`, or for an element without one its generated id. |
| `key:<key>`, `id:<id>` | The element with this `@key`, or this generated id. |
| `text:<substring>`, `text~:<regex>` | The element that holds this text, including a `<Markup>` element with this content. |
| `tag:<name>[attr=value]` | An element by tag and attributes. |
| `path:/0/2/1` | A node by position, text nodes included. |

`find` returns every match, or the first with `--first`. A `find` that matches nothing is not an error: it prints `no matches` (`"matches":[]` with `--json`) and exits 0. Commands that need exactly one element (`inspect`, `tree <selector>`, `click --element`, `keys --element`, `focus --set`) exit 3 with `element_not_found` when nothing matches, and with `ambiguous_selector` (listing the candidates) when several do.

Text selectors match the text in the component tree, which includes the content of `<Markup>` elements, with the markup removed. They do not see text that a component draws itself; `click --text` and `wait --text` match the screen.

In the tree, a `<Markup>` element has a `text` field (`--json`) with its rendered content, the markup removed, like a text node has; its `data-content` attribute stays as it is. In the text output of `tree`, text is shown in quotes on one line with `\n`, `\r`, `\t` and quotes escaped, and whitespace-only text nodes are left out. `--json` keeps them.

## Output and exit codes

Without `--json` the result is text on stdout and errors go to stderr as `razorconsole: <message> [<code>]`. With `--json` every command prints exactly one JSON object on stdout (`--follow` prints one per line):

```json
{"ok":true,"session":"demo","errors":[],"next":1}
{"ok":false,"error":{"code":"process_exited","message":"…","data":{"exitCode":3}}}
```

Each error code maps to one exit code, so scripts can branch without parsing:

| Exit | Meaning | Error codes |
| --- | --- | --- |
| 0 | Success | |
| 1 | `assert` failed, or `doctor` found a failed check | `assertion_failed`, `checks_failed` |
| 2 | Usage error | `usage`, `invalid_params`, `ffmpeg_not_found` |
| 3 | Not found | `session_not_found`, `element_not_found`, `ambiguous_selector`, `element_not_visible`, `element_not_focusable` |
| 4 | The app layer or terminal layer is not available | `app_layer_unavailable`, `input_unavailable`, `screen_unavailable`, `terminal_layer_unavailable` |
| 5 | A wait timed out | `timeout` |
| 6 | The app's process has exited | `process_exited` |
| 7 | No pseudoterminal on this OS | `pty_unsupported` |
| 8 | The session host could not start, or is another version | `host_unavailable`, `host_version_mismatch` |
| 10 | Internal error | `internal` |
| 130 | Cancelled by the user (Ctrl+C) | `cancelled` |

A failed `assert` and a timed-out `wait` carry the screen: in text after a `--- screen ---` line, in JSON as `error.data.screen`.

A failed `assert` also carries `error.data.condition` and `error.data.not`, and for `--focus` and `--route` `error.data.observed`: what the app reported (the focused key, the route). The screen is cut at 8,000 characters, and then `error.data.screenTruncated` is `true`.

It also carries a small tree excerpt of the app (the root and its direct children, without text) as `error.data.tree`, fetched with a budget of its own (about 2s) no matter how much of `--timeout` is left; use `tree --selector` for more. The key is always there: when the tree cannot be fetched it is `null` and `error.data.treeReason` says why, either an app layer reason (`disabled`, `not_connected_yet`, `not_rendered_yet`, `incompatible_protocol`), an error code such as `timeout`, or `too_large` when the excerpt would pass 4,000 characters.

## MCP server

`razorconsole mcp` serves the same operations to an AI agent as a [Model Context Protocol](https://modelcontextprotocol.io) server over stdio. It uses the same session host, state directory and `RAZORCONSOLE_CLI_HOME` as the other commands, so an agent and a developer see the same sessions: `razorconsole list` shows what the agent started. Standard output carries only protocol messages; logs go to standard error. There is no HTTP transport and no recording. `screenshot` can return the screen as an SVG or PNG image. The PNG is drawn by the tool itself with the fonts described under [Recordings](#recordings), so characters they lack, such as CJK, show as outlined boxes; the SVG keeps the real text.

**Claude Code**

```bash
claude mcp add razorconsole -- razorconsole mcp
```

or, for a project, `.mcp.json`:

```json
{
  "mcpServers": {
    "razorconsole": { "command": "razorconsole", "args": ["mcp"] }
  }
}
```

**VS Code** (`.vscode/mcp.json`):

```json
{
  "servers": {
    "razorconsole": { "type": "stdio", "command": "razorconsole", "args": ["mcp"] }
  }
}
```

`-s <name>` and `--timeout <duration>` before `mcp` set the default session and timeout of the tools. Without `-s`, an agent should pass `session` to every call: the current session is shared with the developer, and `start_session` returns the name to use.

### Agent plugin

The [RazorConsole agent plugin](https://github.com/RazorConsole/RazorConsole/tree/main/plugins/razorconsole) installs this MCP server and two skills in one step: `razorconsole` (build apps from the documentation, never from guessed APIs) and `razorconsole-inspect` (run and verify apps with the tools below). It needs the `razorconsole` command on your `PATH`, because the plugin's server is `razorconsole mcp`; install it as shown at the top of this page first.

```bash
# Claude Code
claude plugin marketplace add RazorConsole/RazorConsole
claude plugin install razorconsole@razorconsole

# GitHub Copilot CLI
copilot plugin install RazorConsole/RazorConsole:plugins/razorconsole

# OpenAI Codex (then install razorconsole from the plugins list)
codex plugin marketplace add RazorConsole/RazorConsole

# Google Antigravity (installs from a clone, because the plugin is in a subdirectory)
git clone https://github.com/RazorConsole/RazorConsole
agy plugin install ./RazorConsole/plugins/razorconsole
```

In VS Code, run **Chat: Install Plugin from Source** with `https://github.com/RazorConsole/RazorConsole`. Ollama has no plugin format: run Claude Code or Codex through `ollama launch` with a model that supports tool calling, and install the plugin there. The plugin's README has the details for each client and the `dnx` alternative.

For a walkthrough of the loop with an agent, see [Develop with an AI agent](/blog/develop-with-an-agent/).

### Tools

Each tool runs the operation of the command with the same name and returns what `--json` prints. Tools that read are marked read-only; tools that send input, navigate, stop or restart are marked destructive, so a client can ask before it runs them. Every tool takes an optional `timeout`, and every duration (`timeout`, and `idle` of `wait_for` and `assert`) is either a string with a unit (`500ms`, `10s`, `2m`) or a number of seconds (`30`, `2.5`). A number is seconds, never milliseconds: `60000` is read as 60,000 seconds and refused as over the limit, and the error says to use `60` or `"60s"`, or a string such as `"500ms"` for milliseconds. `wait_for` and `assert` allow a timeout of at most 5 minutes, the others 10.

A selector is always called `selector`, on `send_keys` (focus that element first), `click`, `wait_for` and `assert` (the `selector` condition), `get_tree`, `find_elements` and `inspect_element`. The command-line flags keep their names (`--element`).

| Group | Tools |
| --- | --- |
| Sessions | `start_session`, `list_sessions`, `session_info`, `stop_session`, `restart_session`, `resize_session`, `list_apps`, `attach_app`, `detach_session` |
| Input | `send_keys`, `type_text`, `paste_text`, `send_raw`, `click`, `mouse` (`move`, `down`, `up`, `wheel`) |
| Screen | `screenshot` (`text`, `ansi`, `svg` as markup, `png` as an image, or `json` with styled cells, cursor and modes; optional `region`), `get_frames`, `diff_frames`, `get_output` |
| Recording | `record_start`, `record_stop`, `save_recording` (`last`): write an asciinema `.cast` file and return its `path`, or with `format` `gif` or `mp4` also draw it. `render_recording` draws an existing `.cast`. The drawing tools take `output`, `speed`, `idleLimit`, `fps` and `fontSize` |
| Wait and assert | `wait_for`, `assert` (one condition: `text`, `regex`, `gone`, `idle`, `exit`, `selector`, `focus` or `route`) |
| App layer | `get_tree`, `find_elements`, `get_elements`, `inspect_element`, `inspect_at`, `get_focus`, `set_focus`, `get_route`, `navigate`, `get_errors`, `get_logs`, `get_events`, `get_stats` |
| Environment | `doctor` |

`use`, `host status` and `host stop` have no tool: `use` would change the developer's current session, and stopping the host would end their sessions. `errors --follow` and `logs --follow` are replaced by cursors (below).

### Resources and prompts

| Resource | Content |
| --- | --- |
| `razorconsole://sessions` | The sessions, as `list_sessions` returns them. |
| `razorconsole://session/{name}/screen` | The text on the session's screen now. |
| `razorconsole://session/{name}/tree` | The component tree with layout, as `get_tree` returns it. |

| Prompt | What it asks the agent to do |
| --- | --- |
| `check_keyboard_accessibility` | Walk the focus order with `get_focus` and `send_keys`, and report elements that cannot be reached, show no focus, trap focus or ignore Enter. |
| `check_layout` | Read `get_tree` with layout and `screenshot` at the current size, at 80x24 and at 40x12, and report zero-sized, offscreen and overlapping elements and cut-off text. |

Both take an optional `session`.

### Results and errors

A tool result is one text block with the JSON of the command's `--json` output, `{"ok":true,"session":"s1",…}`. A failed operation is a result with `isError: true` and the same body as the command prints: `{"ok":false,"error":{"code","message","data"}}`, with the codes of the [exit code table](#output-and-exit-codes), such as `element_not_found`, `ambiguous_selector` (with the candidates), `timeout` (with `data.screen`), `process_exited` (with `outputTail` and `lastErrors`) and `host_unavailable`. Arguments that are missing, of the wrong type or refused by the command (two click targets, `delta` on a move) are a `usage` error whose `data.errors` lists every problem. Only a malformed request, an unknown tool, prompt or resource is a JSON-RPC error.

`assert` is the one difference: a condition that does not hold is an answer, not an error. The result is `{"ok":true,"passed":false,"failure":{"code":"assertion_failed","message","data":{"screen",…}}}`. A passing assert has `"passed":true`.

When the client sends `notifications/cancelled`, the running operation is cancelled the way Ctrl+C cancels a command: a wait stops, and the host is told to stop working. The cancelled request gets no answer.

### Size limits

A result that can grow is cut, never silently: it gets a `truncated` array of `{"field","kept","total","hint"}`, and the hint says what to do. A result is at most 100,000 characters of JSON.

| Tool | Limit |
| --- | --- |
| `screenshot` | Rows of `cells` (then `lines`, `ansi`) are cut from the bottom; read a smaller `region`. An `svg` image over the limit is left out whole; read a smaller `region`. |
| `get_frames` | At most 50 frames; the oldest are dropped first. |
| `diff_frames` | Later changed lines are dropped. |
| `get_output` | At most `maxBytes` (default 64 KiB, at most 1 MiB). When more may follow, call again with `since` set to `next`. |
| `get_tree`, `razorconsole://session/{name}/tree` | Without `depth` the tree shows 3 levels and is cut to about 20,000 characters: the deepest levels go first, and the nodes that lost children show `childCount`. An explicit `depth` may return up to 100,000 characters. Start with a small `depth` or a `selector`, and use `find_elements` to locate things. |
| `find_elements`, `get_elements` | At most 100 elements. |
| `get_logs`, `get_errors`, `get_events` | At most `limit` entries (default 100, at most 1000), oldest first. Pass `next` as `since` for the next page. A log `message` is cut at 2,000 characters, an `exception` or error `details` at 4,000, with `…[+N chars]`. |

## What `errors` can and cannot show

`errors` is the app's own record of exceptions its renderer caught. It is not a crash log.

**It shows** the exceptions that reached the renderer:

- an event handler that throws (a click or key handler),
- a component that throws while it is created or rendered.

A frame that could not be built is not in `errors`: it is reported in `logs --level Error`.

Each entry has a sequence number, a time, a `source` (`render`), the exception type, its message and the full stack trace. The app keeps the last 50. The same exceptions are also in `logs --level Error`, and `logs` (the last 1000 entries, Debug and up, whatever other logging providers the app uses) shows more than `errors` does: failures that are only logged, such as the input loop failing on a key, a focus target that could not be updated, or a component that could not be mounted.

**It does not show:**

- exceptions your own code catches,
- failures that are only logged, not rethrown to the renderer (read them with `logs`),
- anything the app prints to the terminal,
- anything thrown outside the renderer, such as on a background thread or in `Main`.

**A crash takes the endpoint with it.** An unhandled exception, `Environment.Exit` or a killed process ends the app, and its diagnostics endpoint goes with it. After that `errors`, `logs`, `tree` and every other app command have nothing to ask. If the app dies during startup, before it registered the endpoint, `errors` never had anything to show.

### When the app exits: `process_exited`

Once the app's process is gone, every command that needs the app or its input fails with exit 6 and `process_exited`. The first one after the exit does too; it does not fall back to `app_layer_unavailable`. To find out why the app died, read the error:

```text
$ razorconsole tree
razorconsole: The process of 'demo' has exited with exit code 3. [process_exited]
--- last errors ---
[1] 2026-10-30T22:05:42.3046102+00:00 render System.InvalidOperationException: diag failure
--- output tail ---
App layer view
…
[Quit]
```

In JSON the same is in `error.data`:

| Field | Content |
| --- | --- |
| `exitCode` | The exit code. Only for sessions the tool started; an attached session has none. |
| `outputTail` | The end of the terminal output as plain text, with escape sequences removed: at most 40 lines and 4 KB. Where .NET prints an unhandled exception, so for a crash it is usually the reason. Only for sessions the tool started, and only when there was any output. |
| `lastErrors` | Up to five of the errors the app reported before it went away, oldest first, in the shape of `errors` entries. For sessions the tool started and for attached ones. |

Two limits to know about:

- The host reads an app's errors about once a second. An error thrown in the last second before the process died can be missing from `lastErrors`, and an app that never registered an endpoint has none.
- `outputTail` is the end of what the terminal received. For a full-screen app that quit normally, that is its last screen, as in the example above. The full output is still there: `screen` and `output` keep working on a PTY session after its process has exited, until you `stop` it.

A crash of an app that never drew anything is the typical case for `outputTail` (the exit code is whatever the platform reports for an unhandled exception; this one is from Windows):

```text
$ razorconsole start demo --dll ./MyApp.dll --no-wait
$ razorconsole wait --exit
the process to exit: met after 1 ms
$ razorconsole keys Tab
razorconsole: The process of 'demo' has exited with exit code -532462766. [process_exited]
--- output tail ---
Unhandled exception. System.InvalidOperationException: diag crash
   at Program.<<Main>$>g__Crash|0_2() in Program.cs:line 78
   at Program.<Main>$(String[] args) in Program.cs:line 32
   at Program.<Main>(String[] args)
```

## `doctor`

`razorconsole doctor` runs nine checks and exits 1 if one fails. It starts the session host if none runs, and stops it again at the end; a host that was already running is left alone.

| Check | What it looks at |
| --- | --- |
| `os.pty` | A pseudoterminal can be created (ConPTY, or `/dev/ptmx`). |
| `os.shell` | On macOS, `/bin/bash` and `/usr/bin/env` exist. |
| `dotnet` | The `dotnet` host is found and lists a runtime. |
| `state.dir` | The state directory is writable and, on Unix, mode 0700. |
| `host.start` | The session host starts (or is already running) and answers. |
| `host.socket` | Its socket or pipe can be opened only by your user. |
| `pty.smoke` | A 20x5 session runs `dotnet --version` and shows its output. |
| `apps.stale` | No discovery files of apps that are gone. `--fix` removes them. |
| `ffmpeg` | `ffmpeg` is found, for MP4 recordings. Without it the check only warns. |

## Notes

- On Windows, ConPTY re-renders what the app wrote, so `output` can differ from the exact bytes the app emitted.
- On Unix the host's socket path has a length limit (104 bytes on macOS). `doctor` reports a `RAZORCONSOLE_CLI_HOME` or `TMPDIR` that is too long.
- The host and the app endpoints are open to your user only. Any process that runs as you can use them, so treat a session like a terminal you left open.
