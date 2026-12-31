import { useEffect, useMemo, useRef, useState } from "react"
import type { CSSProperties } from "react"
import { DiagnosticsError, TerminalView, terminalThemes } from "@razorconsole/workbench"
import type { CellRect, TerminalStatus, TerminalViewHandle } from "@razorconsole/workbench"
import WorkbenchPanels from "@razorconsole/workbench/panels"
import type { ExitDetails, HostClient, Session } from "./host"
import { SizeMenu } from "./SizeMenu"
import { Splitter } from "./Splitter"
import { useSplit } from "./useSplit"

const RESTART_TIMEOUT_MS = 30_000
const STOP_TIMEOUT_MS = 5000
/** The font size, in pixels, at which "Fit to window" fills the page. */
const FIT_FONT_SIZE = 13

/** One session: its live terminal, and what its app knows about itself. */
export function SessionView({ host, session, scheme }: { host: HostClient; session: Session; scheme: "light" | "dark" }) {
  const { name, startedAt } = session
  const [status, setStatus] = useState<TerminalStatus>({ state: "connecting" })
  const [highlight, setHighlight] = useState<CellRect | null>(null)
  const [action, setAction] = useState<{ running?: string; error?: string }>({})
  const [split, setSplit] = useSplit()
  const terminal = useRef<TerminalViewHandle>(null)
  const room = useRef<HTMLDivElement>(null)
  const transport = useMemo(() => host.terminal(name), [host, name])
  const diagnostics = useMemo(() => host.diagnostics(name), [host, name])

  async function run(label: string, request: () => Promise<unknown>) {
    setAction({ running: label })
    try {
      await request()
      setAction({})
    } catch (error) {
      setAction({ error: `${label} failed: ${error instanceof Error ? error.message : String(error)}` })
    }
  }

  return (
    <article className="devui-session" aria-label={name}>
      <header>
        <h2>{name}</h2>
        <span className="devui-state" data-state={session.exited ? "exited" : "running"}>
          {session.exited ? "Exited" : "Running"}
        </span>
        <span className="devui-muted">pid {session.pid}</span>
        <code className="devui-command" title={session.command}>
          {session.command}
        </code>
        {action.running && (
          <span className="devui-muted" role="status">
            {action.running}…
          </span>
        )}
        {session.kind !== "attach" ? (
          <>
            <button
              type="button"
              className="devui-button"
              disabled={!!action.running}
              onClick={() => run("Restart", () => host.request("session.restart", { session: name, timeoutMs: RESTART_TIMEOUT_MS }))}
            >
              Restart
            </button>
            <button
              type="button"
              className="devui-button devui-danger"
              disabled={!!action.running}
              onClick={() => run("Stop", () => host.request("session.stop", { session: name, timeoutMs: STOP_TIMEOUT_MS }))}
            >
              Stop
            </button>
          </>
        ) : (
          <button
            type="button"
            className="devui-button"
            disabled={!!action.running}
            onClick={() => run("Detach", () => host.request("session.detach", { session: name }))}
          >
            Detach
          </button>
        )}
      </header>
      {action.error && (
        <pre className="devui-banner" role="alert">
          {action.error}
        </pre>
      )}
      <div className="devui-columns" style={{ "--split": `${split}%` } as CSSProperties}>
        <section className="devui-screen" aria-label="Screen">
          <div ref={room} className="devui-room" />
          <div className="devui-card devui-window">
            <div className="devui-titlebar">
              <span className="devui-lights" aria-hidden="true">
                <i />
                <i />
                <i />
              </span>
              <span>{name}</span>
              {session.kind === "attach" || session.exited ? (
                <span title={session.kind === "attach" ? "The app's own terminal sets its size" : undefined}>
                  {session.width}×{session.height}
                </span>
              ) : (
                <SizeMenu
                  size={{ cols: session.width, rows: session.height }}
                  sizeToFill={() => terminal.current?.sizeToFill(FIT_FONT_SIZE) ?? null}
                  onResize={({ cols, rows }) =>
                    run("Resize", () => host.request("session.resize", { session: name, width: cols, height: rows }))
                  }
                />
              )}
            </div>
            {status.state === "failed" && <p className="devui-empty">{status.message}</p>}
            <TerminalView
              ref={terminal}
              transport={transport}
              theme={terminalThemes.dark}
              sizing="remote"
              bounds={room}
              highlight={highlight}
              onStatus={setStatus}
              className="devui-terminal"
            />
          </div>
        </section>
        <Splitter split={split} onChange={setSplit} />
        {session.exited ? (
          <ExitReport key={startedAt} host={host} session={session} />
        ) : (
          // A restarted app starts its logs and events over.
          <WorkbenchPanels key={startedAt} source={diagnostics} onHighlight={setHighlight} theme={scheme} className="devui-card devui-panels" />
        )}
      </div>
    </article>
  )
}

/** Why the app ended: its last errors and the end of its output, which the host keeps. */
function ExitReport({ host, session }: { host: HostClient; session: Session }) {
  const { name, exitCode } = session
  const [details, setDetails] = useState<ExitDetails>({})

  useEffect(() => {
    let cancelled = false
    host.diagnostics(name).query("errors", {}).catch((error: unknown) => {
      if (!cancelled && error instanceof DiagnosticsError && error.code === "process_exited") {
        setDetails((error.data ?? {}) as ExitDetails)
      }
    })
    return () => {
      cancelled = true
    }
  }, [host, name])

  return (
    <section className="devui-card devui-panels devui-exit" aria-label="Exit">
      <h3>{exitCode === undefined ? "The app has exited" : `The app has exited with code ${exitCode}`}</h3>
      {details.lastErrors?.map((error, index) => (
        <p key={index} role="alert">
          <strong>{error.type}</strong> {error.message}
        </p>
      ))}
      {details.outputTail && <pre>{details.outputTail}</pre>}
    </section>
  )
}
