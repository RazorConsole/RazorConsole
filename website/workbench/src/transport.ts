export type TerminalSize = { cols: number; rows: number }

/** What a transport drives: the terminal in the page. */
export interface TerminalSink {
  write(data: string | Uint8Array): void
  /** Sets the terminal's size. Only for a transport that owns the size (`sizing: "remote"`). */
  resize(size: TerminalSize): void
}

/** One app's end of a terminal. */
export interface TerminalConnection {
  /** Sends terminal input: keys, pastes and SGR mouse reports. Empty after an idle interval, which resolves a lone Escape. */
  input(data: string): Promise<unknown>
  /** Tells the app the terminal's new size. Not called when the transport owns the size. */
  resize(size: TerminalSize): Promise<unknown>
  close(): void | Promise<void>
}

/**
 * Connects a terminal to an app: over WASM interop on the website, or over a socket to a running process.
 * The transport may write to the sink before `connect` returns.
 */
export interface TerminalTransport {
  connect(sink: TerminalSink, size: TerminalSize): Promise<TerminalConnection>
}
