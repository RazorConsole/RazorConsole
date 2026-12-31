// The shapes of the diagnostics protocol that the panels read.
// They mirror src/RazorConsole.Core/Diagnostics/Protocol/DiagnosticsAppContracts.cs.

export type CellRect = { left: number; top: number; width: number; height: number }

export type ActionableElement = {
  selector: string
  id: string
  tag?: string
  text?: string
  rect?: CellRect
  visible: boolean
  events: string[]
  focusable: boolean
  focused: boolean
  focusKey?: string
  scrollContainer?: string
}

export type TreeNode = {
  id?: string
  path: string
  kind: "element" | "text" | "component" | "region"
  tag?: string
  key?: string
  hook?: string
  text?: string
  attributes?: Record<string, string | null>
  events?: string[]
  rect?: CellRect
  focusKey?: string
  focused?: boolean
  children?: TreeNode[]
}

export type InputEvent = {
  seq: number
  time: string
  source: "terminal" | "browser" | "agent"
  kind: "key" | "text" | "mouse"
  frame: number
  key?: string
  text?: string
  mouse?: { kind: string; x: number; y: number; button?: string; deltaY?: number; modifiers?: string[] }
  focusKey?: string
}

export type LogEntry = {
  seq: number
  time: string
  level: string
  category: string
  message: string
  exception?: string
}

export type CaughtError = { seq: number; time: string; source: string; type: string; message: string; stack: string }

export type Stats = {
  frames: number
  uptimeMs: number
  pipeline: string
  frame: number
  presented?: number
  layouts?: number
}

export type DiagnosticsMethods = {
  elements: { params: { includeHidden?: boolean }; result: { elements: ActionableElement[]; frame: number } }
  tree: { params: { selector?: string; depth?: number }; result: { root?: TreeNode; frame: number } }
  events: { params: { since?: number }; result: { events: InputEvent[]; next: number } }
  logs: { params: { since?: number; level?: string }; result: { entries: LogEntry[]; next: number } }
  errors: { params: { since?: number }; result: { errors: CaughtError[]; next: number } }
  stats: { params: Record<string, never>; result: Stats }
}

/** Reads the diagnostics of one app: over WASM interop on the website, or over a socket to a running process. */
export interface DiagnosticsSource {
  /** Rejects with a {@link DiagnosticsError} when the app answers with an error. */
  query<M extends keyof DiagnosticsMethods>(
    method: M,
    params: DiagnosticsMethods[M]["params"]
  ): Promise<DiagnosticsMethods[M]["result"]>
  /** The screen as an SVG document. */
  screenshot(): Promise<string>
}

/** The app's answer to a request it could not serve. */
export class DiagnosticsError extends Error {
  readonly code: string
  /** Details that depend on the code, such as the last output of a process that exited. */
  readonly data: unknown

  constructor(code: string, message: string, data?: unknown) {
    super(message)
    this.name = "DiagnosticsError"
    this.code = code
    this.data = data
  }
}

/**
 * A source for an app that may be older than the panels: a method that its RazorConsole.Core does not have fails with
 * a message that says what to do. `onMissing` hears which method it was.
 */
export function explainMissingMethods(
  source: DiagnosticsSource,
  onMissing: (method: keyof DiagnosticsMethods) => void
): DiagnosticsSource {
  return {
    async query(method, params) {
      try {
        return await source.query(method, params)
      } catch (error) {
        if (!(error instanceof DiagnosticsError) || error.code !== "method_not_found") throw error
        onMissing(method)
        throw new DiagnosticsError(
          error.code,
          "This app's version of RazorConsole.Core does not support this panel. Update the package to use it."
        )
      }
    },
    screenshot: () => source.screenshot(),
  }
}

/** Takes the result out of a protocol response. */
export function readResponse<T>(json: string): T {
  const response = JSON.parse(json) as { result?: T; error?: { code: string; message: string; data?: unknown } }
  if (response.error) throw new DiagnosticsError(response.error.code, response.error.message, response.error.data)
  return response.result as T
}
