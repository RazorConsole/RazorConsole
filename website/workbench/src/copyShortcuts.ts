import type { Terminal } from "@xterm/xterm"

type CopyTerminal = Pick<Terminal, "attachCustomKeyEventHandler" | "hasSelection" | "clearSelection">

const KEY_C = 67

/**
 * Lets the keyboard copy from the terminal as in native ones. Ctrl+Shift+C copies, and on Windows so does Ctrl+C while
 * text is selected; otherwise Ctrl+C belongs to the app. macOS keeps Cmd+C, which the browser handles.
 */
export function attachCopyShortcuts(
  terminal: CopyTerminal,
  platform: string = navigator.platform,
  // Raises a copy event, which xterm.js answers with its selection. Unlike navigator.clipboard, this also works on
  // pages without HTTPS.
  copy: () => boolean = () => document.execCommand("copy"),
): void {
  if (/^(Mac|iP)/.test(platform)) return
  const windows = platform.startsWith("Win")
  let held = false

  terminal.attachCustomKeyEventHandler(event => {
    // The key code, as xterm.js uses for control characters: it is the same on non-Latin layouts.
    const isCtrlC = event.type === "keydown" && event.keyCode === KEY_C && event.ctrlKey && !event.altKey && !event.metaKey
    if (!isCtrlC) return true

    // Holding Ctrl+C must not reach the app once the first event has cleared the selection.
    if (!event.repeat) {
      const selected = terminal.hasSelection()
      held = event.shiftKey || (windows && selected)
      if (held && selected && copy() && !event.shiftKey) terminal.clearSelection()
    }
    if (!held) return true
    // Ctrl+Shift+C opens the browser's developer tools by default.
    event.preventDefault()
    return false
  })
}
