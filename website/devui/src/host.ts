import { DiagnosticsError } from "@razorconsole/workbench/diagnostics"
import type { DiagnosticsSource, TerminalConnection, TerminalSink, TerminalTransport } from "@razorconsole/workbench"

// The shapes mirror src/RazorConsole.Cli/Host/HostContracts.cs.

export type Session = {
  name: string
  /** `attach`: the app was started elsewhere and has a terminal of its own; the host runs the others. */
  kind: "pty" | "watch" | "attach"
  pid: number
  width: number
  height: number
  command: string
  startedAt: string
  exited: boolean
  exitCode?: number
  appLayer?: { connected: boolean; reason?: string }
  framework?: string
  configuration?: string
}

/** A running app with diagnostics enabled. */
export type RunningApp = { pid: number; name?: string; startedAt: string; directory?: string; session?: string }

/** The details of a `process_exited` error. */
export type ExitDetails = { outputTail?: string; lastErrors?: { type?: string; message?: string }[] }

type HostMethods = {
  "session.list": { params: Record<string, never>; result: { sessions: Session[] } }
  "host.apps": { params: { check: boolean }; result: { apps: RunningApp[] } }
  "session.attach": { params: { pid: number; timeoutMs: number }; result: Session }
  "session.restart": { params: { session: string; timeoutMs: number }; result: Session }
  "session.resize": { params: { session: string; width: number; height: number }; result: { width: number; height: number } }
  "session.stop": { params: { session: string; timeoutMs: number }; result: unknown }
  "session.detach": { params: { session: string }; result: unknown }
  "session.screenshot": { params: { session: string }; result: { text: string } }
  "session.app": { params: { session: string; method: string; params: unknown; timeoutMs: number }; result: unknown }
}

type Answer = { id: number; result?: unknown; error?: { code: string; message: string; data?: unknown } }
type Pending = { resolve: (result: never) => void; reject: (error: Error) => void }

type MirrorMessage =
  | { type: "screen"; cols: number; rows: number; data: string }
  | { type: "output"; data: string }
  | { type: "unavailable" }
  | { type: "ended" }

/** How long an app may take to answer a panel. */
const APP_TIMEOUT_MS = 5000
const RECONNECT_MS = 1000

/** WebSocket.OPEN; Node 20, which runs the tests, has no WebSocket to read it from. */
const SOCKET_OPEN = 1

/** The session host at the other end of the page's sockets. */
export class HostClient {
  private readonly pending = new Map<number, Pending>()
  private socket: Promise<WebSocket> | null = null
  private nextId = 1
  private readonly address: string
  private readonly token: string

  constructor(address: string, token: string) {
    this.address = address
    this.token = token
  }

  /** Rejects with a {@link DiagnosticsError} when the host answers with an error, and with another one when it is gone. */
  async request<M extends keyof HostMethods>(method: M, params: HostMethods[M]["params"]): Promise<HostMethods[M]["result"]> {
    const socket = await this.connect()
    const id = this.nextId++
    return new Promise((resolve, reject) => {
      this.pending.set(id, { resolve, reject })
      socket.send(JSON.stringify({ id, method, params }))
    })
  }

  /** The diagnostics of one session's app. */
  diagnostics(session: string): DiagnosticsSource {
    return {
      query: (method, params) =>
        this.request("session.app", { session, method, params, timeoutMs: APP_TIMEOUT_MS }) as never,
      screenshot: async () => (await this.request("session.screenshot", { session })).text,
    }
  }

  /** The terminal of one session. It comes back by itself when the connection is lost. */
  terminal(session: string): TerminalTransport {
    return {
      connect: sink => {
        const mirror = new Mirror(sink, () => new WebSocket(this.url("/terminal", { session })))
        return mirror.start()
      },
    }
  }

  private url(path: string, query: Record<string, string> = {}): string {
    return `${this.address}${path}?${new URLSearchParams({ t: this.token, ...query })}`
  }

  private connect(): Promise<WebSocket> {
    this.socket ??= new Promise((resolve, reject) => {
      const socket = new WebSocket(this.url("/rpc"))
      socket.onopen = () => resolve(socket)
      socket.onmessage = event => this.receive(JSON.parse(event.data as string) as Answer)
      // An error is always followed by a close.
      socket.onclose = () => {
        this.socket = null
        const error = new Error("The session host is not reachable.")
        reject(error)
        for (const request of this.pending.values()) request.reject(error)
        this.pending.clear()
      }
    })
    return this.socket
  }

  private receive({ id, result, error }: Answer): void {
    const request = this.pending.get(id)
    this.pending.delete(id)
    if (error) request?.reject(new DiagnosticsError(error.code, error.message, error.data))
    else request?.resolve(result as never)
  }
}

/** Keeps one terminal connected to its session. */
export class Mirror {
  private readonly sink: TerminalSink
  private readonly open: () => WebSocket
  private readonly reconnectMs: number
  private socket: WebSocket | null = null
  private timer: ReturnType<typeof setTimeout> | undefined
  private finished = false

  constructor(sink: TerminalSink, open: () => WebSocket, reconnectMs = RECONNECT_MS) {
    this.sink = sink
    this.open = open
    this.reconnectMs = reconnectMs
  }

  /** Resolves with the first screen. */
  start(): Promise<TerminalConnection> {
    const connection: TerminalConnection = {
      // Empty input marks an idle interval, which the app sees on its own terminal.
      input: async data => {
        if (data && this.socket?.readyState === SOCKET_OPEN) this.socket.send(data)
      },
      resize: async () => {},
      close: () => {
        this.finish()
        this.socket?.close()
      },
    }
    return new Promise((resolve, reject) => {
      this.connect(() => resolve(connection), reject)
    })
  }

  private connect(onScreen: () => void, onUnavailable: (error: Error) => void): void {
    const socket = this.open()
    this.socket = socket
    socket.onmessage = event => {
      const message = JSON.parse(event.data as string) as MirrorMessage
      switch (message.type) {
        case "screen":
          this.sink.resize({ cols: message.cols, rows: message.rows })
          this.sink.write(message.data)
          onScreen()
          break
        case "output":
          this.sink.write(message.data)
          break
        case "unavailable":
          this.finish()
          onUnavailable(new Error("This app uses a version of RazorConsole that cannot show its screen here."))
          break
        case "ended":
          this.finish()
          break
      }
    }
    socket.onclose = () => {
      if (!this.finished) this.timer = setTimeout(() => this.connect(onScreen, onUnavailable), this.reconnectMs)
    }
  }

  private finish(): void {
    this.finished = true
    clearTimeout(this.timer)
  }
}
