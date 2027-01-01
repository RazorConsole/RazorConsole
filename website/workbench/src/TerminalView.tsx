import type { ITheme } from "@xterm/xterm"
import "@xterm/xterm/css/xterm.css"
import { useEffect, useImperativeHandle, useRef } from "react"
import type { CSSProperties, Ref, RefObject } from "react"
import type { CellRect } from "./diagnostics"
import type { TerminalSize, TerminalTransport } from "./transport"
import { WebTerminal } from "./WebTerminal"
import type { TerminalSizing } from "./WebTerminal"

export type TerminalStatus =
  | { state: "connecting" }
  | { state: "connected" }
  | { state: "failed"; message: string }

export type TerminalViewHandle = {
  /** The size at which the terminal would fill the room it has in a font of `fontSize` pixels; null before it is shown. */
  sizeToFill: (fontSize: number) => TerminalSize | null
}

export interface TerminalViewProps {
  ref?: Ref<TerminalViewHandle>
  /** Changing the transport starts a new terminal, so keep it stable between renders. */
  transport: TerminalTransport
  theme: ITheme
  sizing?: TerminalSizing
  /** With `remote` sizing, the element whose room the screen may take, so that this one can be as small as the screen. */
  bounds?: RefObject<HTMLElement | null>
  /** A part of the screen to mark, in cells. */
  highlight?: CellRect | null
  /** Must be stable between renders. */
  onStatus?: (status: TerminalStatus) => void
  id?: string
  className?: string
  style?: CSSProperties
}

export function TerminalView({
  ref,
  transport,
  theme,
  sizing = "container",
  bounds,
  highlight = null,
  onStatus,
  id,
  className,
  style,
}: TerminalViewProps) {
  const hostRef = useRef<HTMLDivElement>(null)
  const terminalRef = useRef<WebTerminal | null>(null)
  const themeRef = useRef(theme)
  useImperativeHandle(ref, () => ({ sizeToFill: fontSize => terminalRef.current?.sizeToFill(fontSize) ?? null }), [])

  // Before the terminal starts, so it starts with this theme; a later change never restarts it.
  useEffect(() => {
    themeRef.current = theme
    terminalRef.current?.setTheme(theme)
  }, [theme])

  useEffect(() => {
    if (!hostRef.current) return

    const terminal = new WebTerminal(hostRef.current, { transport, sizing, bounds: bounds?.current, theme: themeRef.current })
    terminalRef.current = terminal
    let cancelled = false
    onStatus?.({ state: "connecting" })
    terminal.start().then(
      () => {
        if (!cancelled) onStatus?.({ state: "connected" })
      },
      (error: unknown) => {
        if (cancelled) return
        console.error("Failed to start the terminal:", error)
        const message = error instanceof Error ? error.message : "Failed to initialize the terminal"
        onStatus?.({ state: "failed", message })
      }
    )

    return () => {
      cancelled = true
      if (terminalRef.current === terminal) terminalRef.current = null
      // After xterm.js ran the frame it may have scheduled; it reads the disposed renderer otherwise.
      setTimeout(() => terminal.dispose(), 0)
    }
  }, [transport, sizing, bounds, onStatus])

  useEffect(() => {
    terminalRef.current?.highlight(highlight)
  }, [highlight])

  return <div ref={hostRef} id={id} className={className} style={style} />
}
