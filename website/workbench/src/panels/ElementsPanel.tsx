import { useCallback, useEffect } from "react"
import type { CellRect, DiagnosticsSource } from "../diagnostics"
import { formatRect } from "./format"
import { PanelMessage } from "./shared"
import { usePolling } from "./usePolling"

type Props = { source: DiagnosticsSource; onHighlight: (rect: CellRect | null) => void }

export function ElementsPanel({ source, onHighlight }: Props) {
  const read = useCallback(() => source.query("elements", {}).then(result => result.elements), [source])
  const { data: elements, error } = usePolling(read, 500)
  useEffect(() => () => onHighlight(null), [onHighlight])

  if (error) return <PanelMessage error={error} />
  if (!elements) return <PanelMessage>Reading the elements…</PanelMessage>
  if (elements.length === 0) return <PanelMessage>This app has nothing to click, type into or focus.</PanelMessage>

  return (
    <ul className="rcw-list" aria-label="Elements a user can act on">
      {elements.map(element => (
        <li
          key={element.id}
          data-selector={element.selector}
          className={element.visible ? undefined : "rcw-dim"}
          onPointerEnter={() => onHighlight(element.rect ?? null)}
          onPointerLeave={() => onHighlight(null)}
        >
          <div className="rcw-row">
            <code className="rcw-strong">{element.selector}</code>
            {element.focused && <span className="rcw-badge">focused</span>}
            {!element.visible && <span className="rcw-badge rcw-badge-muted">not on screen</span>}
            <span className="rcw-end">{element.rect && formatRect(element.rect)}</span>
          </div>
          {element.text && <div className="rcw-text">{element.text}</div>}
          <div className="rcw-muted">
            {[element.tag, ...element.events, element.focusable ? "focusable" : ""].filter(Boolean).join(" · ")}
          </div>
        </li>
      ))}
    </ul>
  )
}
