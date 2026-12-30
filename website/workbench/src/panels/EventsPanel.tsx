import { useCallback } from "react"
import type { DiagnosticsSource } from "../diagnostics"
import { describe, formatTime, newestFirst } from "./format"
import { PanelMessage } from "./shared"
import { useLog } from "./usePolling"

export function EventsPanel({ source }: { source: DiagnosticsSource }) {
  const read = useCallback(
    (since?: number) => source.query("events", { since }).then(({ events, next }) => ({ items: events, next })),
    [source]
  )
  const { data: events, error } = useLog(read, 300)

  if (error) return <PanelMessage error={error} />
  if (!events) return <PanelMessage>Reading the events…</PanelMessage>
  if (events.length === 0) return <PanelMessage>No input yet. Click the terminal and press a key.</PanelMessage>

  return (
    <ol className="rcw-list" reversed aria-label="Input the app received, newest first">
      {newestFirst(events).map(event => (
        <li key={event.seq} data-source={event.source} data-kind={event.kind}>
          <div className="rcw-row">
            <span className={`rcw-badge rcw-source-${event.source}`}>{event.source}</span>
            <code className="rcw-strong">{describe(event)}</code>
            <time className="rcw-end" dateTime={event.time}>
              {formatTime(event.time)}
            </time>
          </div>
          <div className="rcw-muted">
            {event.focusKey ? `focus ${event.focusKey} · ` : ""}frame {event.frame}
          </div>
        </li>
      ))}
    </ol>
  )
}
