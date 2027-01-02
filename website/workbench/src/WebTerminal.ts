import type { FitAddon } from "@xterm/addon-fit"
import type { ITerminalOptions, ITheme, Terminal } from "@xterm/xterm"
import { attachCopyShortcuts } from "./copyShortcuts"
import type { CellRect } from "./diagnostics"
import { MAX_FONT_SIZE, MIN_FONT_SIZE, fitCells, fitFontSize } from "./fontSize"
import { attachTerminalInput } from "./terminalInput"
import type { TerminalConnection, TerminalSize, TerminalTransport } from "./transport"

/**
 * Who sets the terminal's size.
 * `container`: the page; columns and rows follow the host element, and the app is told.
 * `remote`: the transport; the font size follows the host element, so the whole screen stays visible.
 */
export type TerminalSizing = "container" | "remote"

export type WebTerminalOptions = {
  transport: TerminalTransport
  theme: ITheme
  sizing?: TerminalSizing
  /** With `remote` sizing, the element whose room the screen may take. The host element by default. */
  bounds?: HTMLElement | null
}

const TERMINAL_OPTIONS: ITerminalOptions = {
  fontFamily: "'Cascadia Code', 'Fira Code', Consolas, Menlo, 'Courier New', monospace",
  fontSize: 14,
  lineHeight: 1,
  cursorBlink: true,
  scrollback: 1000,
  cursorInactiveStyle: "none",
  allowProposedApi: true,
  minimumContrastRatio: 1,
  allowTransparency: true,
  convertEol: true,
}

/** An xterm.js terminal in a host element, connected to an app through a transport. */
export class WebTerminal {
  private readonly host: HTMLElement
  private readonly options: WebTerminalOptions
  private readonly cleanups: (() => void)[] = []
  private theme: ITheme
  private terminal: Terminal | null = null
  private fitAddon: FitAddon | null = null
  private highlighted: HTMLElement | null = null
  private disposed = false

  constructor(host: HTMLElement, options: WebTerminalOptions) {
    this.host = host
    this.options = options
    this.theme = options.theme
  }

  /** Opens the terminal and connects it. Resolves early, without connecting, when disposed meanwhile. */
  async start(): Promise<void> {
    // Loaded here, because xterm.js needs a browser and pages are also rendered on the server.
    const [{ Terminal }, { FitAddon }, { Unicode11Addon }] = await Promise.all([
      import("@xterm/xterm"),
      import("@xterm/addon-fit"),
      import("@xterm/addon-unicode11"),
    ])
    if (this.disposed) return

    const mirror = this.options.sizing === "remote"
    const terminal = new Terminal({ ...TERMINAL_OPTIONS, convertEol: !mirror, theme: this.theme })
    this.terminal = terminal
    if (mirror) ignoreQueries(terminal)
    this.fitAddon = new FitAddon()
    terminal.loadAddon(this.fitAddon)
    // Emoji take two cells, as in RazorConsole's layout; by default xterm.js gives them one.
    terminal.loadAddon(new Unicode11Addon())
    terminal.unicode.activeVersion = "11"
    terminal.open(this.host)
    attachCopyShortcuts(terminal)
    this.fit()

    const observer = new ResizeObserver(() => this.fit())
    observer.observe(this.bounds)
    this.cleanups.push(() => observer.disconnect())

    const connectedSize = { cols: terminal.cols, rows: terminal.rows }
    const connection = await this.options.transport.connect(
      {
        write: data => {
          if (!this.disposed) terminal.write(data)
        },
        resize: size => this.setRemoteSize(size),
      },
      connectedSize
    )
    if (this.disposed) {
      await connection.close()
      return
    }

    this.attach(terminal, connection, connectedSize)
  }

  setTheme(theme: ITheme): void {
    this.theme = theme
    if (this.terminal) this.terminal.options.theme = theme
  }

  /** Marks a part of the screen, in cells. Null removes the mark. */
  highlight(rect: CellRect | null): void {
    this.highlighted?.remove()
    this.highlighted = null
    const terminal = this.terminal
    const screen = terminal?.element?.querySelector(".xterm-screen")
    if (!terminal || !screen || !rect) return

    // In percent of the screen, so the mark stays right when the font size changes.
    const mark = document.createElement("div")
    mark.className = "rcw-highlight"
    mark.style.left = `${(rect.left / terminal.cols) * 100}%`
    mark.style.top = `${(rect.top / terminal.rows) * 100}%`
    mark.style.width = `${(rect.width / terminal.cols) * 100}%`
    mark.style.height = `${(rect.height / terminal.rows) * 100}%`
    screen.append(mark)
    this.highlighted = mark
  }

  /** The size at which the terminal would fill the room it has in a font of `fontSize` pixels. */
  sizeToFill(fontSize: number): TerminalSize | null {
    const terminal = this.terminal
    const screen = terminal?.element?.querySelector(".xterm-screen")
    if (!terminal || !screen) return null

    // Measured at that font size, because cells are rounded to device pixels and do not scale evenly.
    const current = terminal.options.fontSize
    terminal.options.fontSize = fontSize
    const box = screen.getBoundingClientRect()
    terminal.options.fontSize = current
    return fitCells(terminal, box, contentSize(this.bounds))
  }

  dispose(): void {
    if (this.disposed) return
    this.disposed = true
    for (const cleanup of this.cleanups.splice(0)) cleanup()
    this.terminal?.dispose()
    this.terminal = null
    this.fitAddon = null
  }

  private get bounds(): HTMLElement {
    return this.options.bounds ?? this.host
  }

  private attach(terminal: Terminal, connection: TerminalConnection, connectedSize: TerminalSize): void {
    const ownsSize = this.options.sizing !== "remote"
    // xterm owns browser clipboard handling; its paste output arrives through onData.
    const input = attachTerminalInput(
      terminal,
      data => connection.input(data),
      async (cols, rows) => {
        if (ownsSize) await connection.resize({ cols, rows })
      }
    )
    this.cleanups.push(() => {
      input.dispose()
      Promise.resolve(connection.close()).catch(console.error)
    })

    // The page may have resized the terminal while the app was starting.
    if (ownsSize && (terminal.cols !== connectedSize.cols || terminal.rows !== connectedSize.rows)) {
      connection.resize({ cols: terminal.cols, rows: terminal.rows }).catch(console.error)
    }
  }

  private setRemoteSize({ cols, rows }: TerminalSize): void {
    if (this.disposed || !this.terminal || this.options.sizing !== "remote") return
    this.terminal.resize(cols, rows)
    this.fitFont()
  }

  private fit(): void {
    if (this.disposed) return
    try {
      if (this.options.sizing === "remote") {
        this.fitFont()
      } else {
        this.fitAddon?.fit()
      }
    } catch (error) {
      console.warn("Failed to fit terminal:", error)
    }
  }

  private fitFont(): void {
    const terminal = this.terminal
    const screen = terminal?.element?.querySelector(".xterm-screen")
    if (!terminal || !screen) return

    const current = terminal.options.fontSize ?? MIN_FONT_SIZE
    const available = contentSize(this.bounds)
    const drawn = screen.getBoundingClientRect()
    if (drawn.width <= 0 || drawn.height <= 0 || available.width <= 0 || available.height <= 0) return
    let size = fitFontSize(current, drawn, available)

    // Cells are rounded to device pixels, so a scaled screen can still be slightly too small or too large.
    const fits = (candidate: number) => {
      terminal.options.fontSize = candidate
      const box = screen.getBoundingClientRect()
      return box.width <= available.width && box.height <= available.height
    }
    while (size < MAX_FONT_SIZE && fits(size + 0.5)) size += 0.5
    while (size > MIN_FONT_SIZE && !fits(size)) size -= 0.5
    terminal.options.fontSize = size
  }
}

/**
 * A transport that owns the size has a terminal of its own at the other end, which already answered the app's questions
 * about the terminal. A second answer from here would reach the app as if it had been typed.
 */
export function ignoreQueries({ parser }: Pick<Terminal, "parser">): void {
  const ignore = () => true
  // Device attributes, status and cursor position reports, and mode requests.
  for (const prefix of [undefined, ">", "=", "?"]) parser.registerCsiHandler({ prefix, final: "c" }, ignore)
  for (const prefix of [undefined, "?"]) {
    parser.registerCsiHandler({ prefix, final: "n" }, ignore)
    parser.registerCsiHandler({ prefix, intermediates: "$", final: "p" }, ignore)
  }
  parser.registerDcsHandler({ intermediates: "$", final: "q" }, ignore)
  // Colors: these also set them, so only the questions are ignored.
  for (const code of [4, 10, 11, 12]) parser.registerOscHandler(code, data => data.includes("?"))
}

/** The room inside an element's padding. */
function contentSize(element: HTMLElement): { width: number; height: number } {
  const style = getComputedStyle(element)
  return {
    width: element.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight),
    height: element.clientHeight - parseFloat(style.paddingTop) - parseFloat(style.paddingBottom),
  }
}
