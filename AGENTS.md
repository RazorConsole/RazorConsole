# Agent instructions

Instructions for AI coding agents working in this repository. Coding conventions, the development workflow and release-note guidance are in [`.github/copilot-instructions.md`](.github/copilot-instructions.md); follow them too.

## Keep the docs up to date

Documentation is part of the change. When a change adds, removes, renames or changes the behavior of something a user can see, update the docs in the same pull request. Do not leave it for a follow-up.

Before you finish, check which of these your change affects:

| If you change | Check |
| --- | --- |
| A built-in component (added, removed, renamed, new or changed parameters) | [`README.md`](README.md) (component table), [`website/src/docs/built-in-components.md`](website/src/docs/built-in-components.md), [`website/src/data/components.ts`](website/src/data/components.ts), and the Gallery page in [`gallery/RazorConsole.Gallery`](gallery/RazorConsole.Gallery) |
| Public API, hosting or configuration (`UseRazorConsole`, options, services) | [`README.md`](README.md) (quick start), the matching guide under [`website/src/docs/`](website/src/docs/), and samples under [`examples/`](examples/) and [`tutorial/`](tutorial/) that use it |
| Layout, scrolling, focus, input, routing or rendering | The matching guide under [`website/src/docs/`](website/src/docs/) and the design note under [`design-doc/`](design-doc/) |
| `RazorConsole.Testing` | [`src/RazorConsole.Testing/README.md`](src/RazorConsole.Testing/README.md) and [`website/src/docs/testing.md`](website/src/docs/testing.md) |
| `RazorConsole.Cli` or its MCP server | [`src/RazorConsole.Cli/README.md`](src/RazorConsole.Cli/README.md), [`website/src/docs/cli.md`](website/src/docs/cli.md), and the skills in [`plugins/razorconsole/skills/`](plugins/razorconsole/skills/) |
| Install scripts, packages or supported .NET versions | [`README.md`](README.md) (badges, install commands) and [`CONTRIBUTING.md`](CONTRIBUTING.md) |

Rules for doc edits:

- Every code sample you add or change must compile against the current code. Use real component and parameter names; do not guess them.
- When you remove or rename something, search the repository (`README.md`, `website/src/docs/`, `design-doc/`, `examples/`, `tutorial/`, `plugins/`) for the old name and update or remove every mention.
- When you rename a heading, search for links to its anchor (for example `README.md#quick-start`) and update them.
- Keep the README short. Put details in a guide under `website/src/docs/` and link to it from the README instead of copying it.
- If the change is notable for users, add it to the draft release notes under [`release-notes/`](release-notes/) for the upcoming version.
