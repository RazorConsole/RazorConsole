# RazorConsole.Cli

`razorconsole` drives [RazorConsole](https://github.com/RazorConsole/RazorConsole) apps from the command line. It starts an app in a pseudoterminal, presses keys and clicks, waits for the screen to reach a state, and reads the app's component tree, focus, route, errors and logs. Results can be JSON with fixed exit codes, for shell scripts, CI jobs and AI agents.

## Install

```bash
dotnet tool install --global RazorConsole.Cli --prerelease
razorconsole doctor
```

Needs .NET 8 or newer. Sessions run in ConPTY on Windows 10 version 1809 or later, and in a POSIX PTY on Linux and macOS.

Each [GitHub release](https://github.com/RazorConsole/RazorConsole/releases) also has a Native AOT build as `razorconsole-<version>-<platform>.zip` (Windows) or `.tar.gz` (Linux and macOS), for x64 and arm64. Unpack it and run `razorconsole`; it needs no .NET runtime of its own, though the apps it runs (`--project`, `--dll`) still do.

## Use

```bash
razorconsole start demo --project ./MyApp   # build, run, wait for the first frame
razorconsole wait --text "Welcome"
razorconsole tree --depth 2
razorconsole click --element hook:save      # a real mouse click on the element
razorconsole assert --text "clicked: 1"     # exit 1 if it does not hold
razorconsole screen
razorconsole stop
```

Record a session as a GIF, or as an MP4 if ffmpeg is installed:

```bash
razorconsole record start
razorconsole keys Tab Enter
razorconsole record stop -o demo.gif
```

The terminal commands work with any program. The app commands (`tree`, `find`, `elements`, `inspect`, `focus`, `route`, `errors`, `logs`, `events`, `stats`, and `--element` selectors) need the app's diagnostics endpoint, which a RazorConsole app registers only when its host environment is `Development` or its entry assembly is a Debug build. Release builds never do.

## Develop an app

```bash
cd MyApp
razorconsole dev --open
```

`dev` builds and runs the project in a session, updates the running app when you save a file (hot reload), and logs compiler errors, crashes and the errors the app caught. Press `v` to use the app in the same terminal (`Ctrl+]` returns), or open it in the workbench below. The app keeps its state, except after a change that needs a restart; `dev` then restarts it by itself. An app that does not support hot reload restarts on each change. [Chapter 10 of the tutorial](https://razorconsole.com/docs/tutorial/razorconsole-dev/) builds a small app this way, with a video.

## Workbench: sessions in the browser

`start` prints the address of the workbench, a page that the session host serves on your machine only. It shows each session's live terminal, which you can click and type in, next to the app's elements, component tree, input events, logs, errors and frame counts. Click the terminal's size to give the app another one. `razorconsole host status` prints the address again, and `start --no-ui` leaves the server out.

The page also lists apps that you started some other way, such as with `dotnet run` or from an IDE; click one to watch and use it. `razorconsole apps` lists them in the terminal, and `razorconsole attach <pid>` attaches to one.

## MCP server for AI agents

`razorconsole mcp` serves the same operations as an [MCP](https://modelcontextprotocol.io) server over stdio: tools for sessions, input, the screen, waits and asserts, and the app layer, resources for the sessions, screen and tree, and prompts for keyboard-accessibility and layout checks. It shares the session host with the command line, so an agent and a developer see the same sessions.

```bash
claude mcp add razorconsole -- razorconsole mcp
```

For VS Code, add `{"servers":{"razorconsole":{"type":"stdio","command":"razorconsole","args":["mcp"]}}}` to `.vscode/mcp.json`. Tool results are the `--json` output of the commands, a failed operation is a result with `isError` and the same error code, and long results are cut with a `truncated` marker. See the documentation for the tools and limits.

## When an app crashes

A crash ends the app's process and its diagnostics endpoint with it, so `errors` and `logs` cannot be read afterwards. Every later command fails with exit 6 (`process_exited`), and the error carries the exit code, `outputTail` (the end of the terminal output as plain text, where .NET prints an unhandled exception) and `lastErrors` (the last errors the app reported before it went away). In text mode they are printed after the message.

## Documentation

The full guide, with every command, the selectors, the JSON output and the exit codes: <https://razorconsole.com/blog/cli/>

## License

MIT
