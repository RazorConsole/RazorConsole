import { useCallback, useState } from "react"
import type { DiagnosticsSource } from "../diagnostics"
import { formatTime, newestFirst } from "./format"
import { PanelMessage } from "./shared"
import { useLog } from "./usePolling"

const levels = ["Debug", "Information", "Warning", "Error"] as const

export function LogsPanel({ source }: { source: DiagnosticsSource }) {
  const [level, setLevel] = useState<(typeof levels)[number]>("Information")
  const readErrors = useCallback(
    (since?: number) => source.query("errors", { since }).then(({ errors, next }) => ({ items: errors, next })),
    [source]
  )
  const readLogs = useCallback(
    (since?: number) => source.query("logs", { since, level }).then(({ entries, next }) => ({ items: entries, next })),
    [source, level]
  )
  const errors = useLog(readErrors, 1000)
  const logs = useLog(readLogs, 1000)

  return (
    <>
      <h3>Errors</h3>
      {errors.error && <PanelMessage error={errors.error} />}
      {errors.data?.length === 0 && <PanelMessage>No component threw an error.</PanelMessage>}
      <ol className="rcw-list" aria-label="Errors the app caught">
        {newestFirst(errors.data ?? []).map(error => (
          <li key={error.seq} className="rcw-error">
            <details>
              <summary>
                {error.type}: {error.message}
              </summary>
              <pre>{error.stack}</pre>
            </details>
          </li>
        ))}
      </ol>

      <div className="rcw-row">
        <h3>Logs</h3>
        <label className="rcw-end">
          Level{" "}
          <select value={level} onChange={event => setLevel(event.target.value as typeof level)}>
            {levels.map(name => (
              <option key={name}>{name}</option>
            ))}
          </select>
        </label>
      </div>
      {logs.error && <PanelMessage error={logs.error} />}
      {logs.data?.length === 0 && <PanelMessage>No log entries at this level.</PanelMessage>}
      <ol className="rcw-list" aria-label="Log entries, newest first">
        {newestFirst(logs.data ?? []).map(entry => (
          <li key={entry.seq} data-level={entry.level} className={entry.level === "Error" || entry.level === "Critical" ? "rcw-error" : undefined}>
            <div className="rcw-row">
              <span className="rcw-badge rcw-badge-muted">{entry.level}</span>
              <span className="rcw-muted">{entry.category}</span>
              <time className="rcw-end" dateTime={entry.time}>
                {formatTime(entry.time)}
              </time>
            </div>
            <div className="rcw-text">{entry.message}</div>
            {entry.exception && <pre>{entry.exception}</pre>}
          </li>
        ))}
      </ol>
    </>
  )
}
