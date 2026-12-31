import { useId, useMemo, useRef, useState } from "react"
import type { KeyboardEvent, ReactNode } from "react"
import type { CellRect, DiagnosticsSource } from "../diagnostics"
import { explainMissingMethods } from "../diagnostics"
import { ElementsPanel } from "./ElementsPanel"
import { EventsPanel } from "./EventsPanel"
import { LogsPanel } from "./LogsPanel"
import { ScreenshotPanel } from "./ScreenshotPanel"
import { StatsPanel } from "./StatsPanel"
import { TreePanel } from "./TreePanel"
import "../workbench.css"

export interface WorkbenchPanelsProps {
  /** Must be stable between renders: a new source means another app. */
  source: DiagnosticsSource
  /** Shows a part of the screen on the terminal; called with null when nothing is pointed at. */
  onHighlight?: (rect: CellRect | null) => void
  theme?: "light" | "dark"
  className?: string
}

const panels = [
  { id: "elements", label: "Elements" },
  { id: "tree", label: "Tree" },
  { id: "events", label: "Events" },
  { id: "logs", label: "Logs" },
  { id: "stats", label: "Frames" },
  { id: "screenshot", label: "Screenshot" },
] as const

type PanelId = (typeof panels)[number]["id"]

/** What the app knows about itself, one panel at a time. Only the open panel asks the app. */
export default function WorkbenchPanels({ source, onHighlight, theme = "light", className = "" }: WorkbenchPanelsProps) {
  const [chosen, setChosen] = useState<PanelId | null>(null)
  // The source without elements, not a flag, so that another app starts on its own first panel.
  const [withoutElements, setWithoutElements] = useState<DiagnosticsSource | null>(null)
  const app = useMemo(
    () => explainMissingMethods(source, method => method === "elements" && setWithoutElements(source)),
    [source]
  )
  // Until the user picks a panel, an app that is too old for Elements shows its tree.
  const open = chosen ?? (withoutElements === source ? "tree" : "elements")
  const tabsRef = useRef<HTMLDivElement>(null)
  const prefix = useId()
  const highlight = onHighlight ?? (() => {})

  function select(id: PanelId) {
    highlight(null)
    setChosen(id)
  }

  // Tabs are one stop in the page's tab order; the arrow keys move between them.
  function moveTab(event: KeyboardEvent) {
    const index = panels.findIndex(panel => panel.id === open)
    const last = panels.length - 1
    const target = { ArrowRight: index === last ? 0 : index + 1, ArrowLeft: index === 0 ? last : index - 1, Home: 0, End: last }[event.key]
    if (target === undefined) return
    event.preventDefault()
    select(panels[target].id)
    tabsRef.current?.querySelectorAll<HTMLElement>("[role=tab]")[target]?.focus()
  }

  const content: Record<PanelId, () => ReactNode> = {
    elements: () => <ElementsPanel source={app} onHighlight={highlight} />,
    tree: () => <TreePanel source={app} onHighlight={highlight} />,
    events: () => <EventsPanel source={app} />,
    logs: () => <LogsPanel source={app} />,
    stats: () => <StatsPanel source={app} />,
    screenshot: () => <ScreenshotPanel source={app} />,
  }

  return (
    <section className={`rcw ${className}`} data-theme={theme} aria-label="Workbench">
      <div ref={tabsRef} className="rcw-tabs" role="tablist" aria-label="Workbench panels" onKeyDown={moveTab}>
        {panels.map(panel => (
          <button
            key={panel.id}
            type="button"
            role="tab"
            id={`${prefix}-tab-${panel.id}`}
            data-panel={panel.id}
            aria-selected={open === panel.id}
            aria-controls={`${prefix}-panel`}
            tabIndex={open === panel.id ? 0 : -1}
            onClick={() => select(panel.id)}
          >
            {panel.label}
          </button>
        ))}
      </div>
      <div
        className="rcw-panel"
        role="tabpanel"
        id={`${prefix}-panel`}
        aria-labelledby={`${prefix}-tab-${open}`}
        data-panel={open}
        tabIndex={0}
      >
        {content[open]()}
      </div>
    </section>
  )
}
