import { Suspense, lazy, useEffect, useMemo, useState } from "react"
import { createPortal } from "react-dom"
import { TerminalView, terminalThemes } from "@razorconsole/workbench"
import type { CellRect, TerminalStatus } from "@razorconsole/workbench"
import { createWasmDiagnostics, createWasmTransport } from "@/lib/wasmTerminal"
import { useResolvedTheme } from "@/hooks/useTheme"
import { cn } from "@/lib/utils"

// Loaded when a reader first opens the workbench; most only look at the preview.
const WorkbenchPanels = lazy(() => import("@razorconsole/workbench/panels"))

/** `preview` shows the terminal alone, `workbench` adds what the app knows about itself. */
export type PreviewView = "preview" | "workbench"

interface XTermPreviewProps {
  elementId: string
  componentId?: string
  /** Only the terminal: no title bar. The parent shows a `ViewSwitch` if it offers the workbench. */
  embedded?: boolean
  className?: string
  style?: React.CSSProperties
  /** The view to show, when the parent keeps it (for example in the URL). */
  view?: PreviewView
  onViewChange?: (view: PreviewView) => void
  /** Where to put the workbench panels, when they do not belong next to the terminal. */
  panelsHost?: HTMLElement | null
}

export default function XTermPreview({
  elementId,
  componentId = elementId,
  embedded = false,
  className = "",
  style,
  view,
  onViewChange,
  panelsHost,
}: XTermPreviewProps) {
  const [status, setStatus] = useState<TerminalStatus>({ state: "connecting" })
  const [isMounted, setIsMounted] = useState(false)
  const [ownView, setOwnView] = useState<PreviewView>("preview")
  const [highlight, setHighlight] = useState<CellRect | null>(null)
  const colorScheme = useResolvedTheme() === "dark" ? "dark" : "light"
  const theme = terminalThemes[colorScheme]
  const transport = useMemo(
    () => createWasmTransport(elementId, componentId),
    [elementId, componentId]
  )
  const diagnostics = useMemo(() => createWasmDiagnostics(elementId), [elementId])
  const showWorkbench = (view ?? ownView) === "workbench"
  const panelsBeside = showWorkbench && !panelsHost

  useEffect(() => {
    setIsMounted(true)
  }, [])

  function changeView(next: PreviewView) {
    setHighlight(null)
    setOwnView(next)
    onViewChange?.(next)
  }

  // Render empty placeholder if not mounted (SSG)
  if (!isMounted) {
    return <div className={className} style={{ minHeight: "300px", ...style }} />
  }

  if (status.state === "failed") {
    return (
      <div className="rounded bg-red-50 p-4 text-red-600 dark:bg-red-900/20 dark:text-red-400">
        Error: {status.message}
      </div>
    )
  }

  const panels = showWorkbench && status.state === "connected" && (
    <div
      className={cn(
        "flex h-96 min-w-0 flex-col border-t border-slate-200 dark:border-slate-800",
        panelsBeside && "@3xl:h-[30rem] @3xl:w-[45%] @3xl:border-t-0 @3xl:border-l"
      )}
      style={{ backgroundColor: theme.background }}
    >
      <Suspense fallback={<p className="p-4 text-sm text-slate-500">Loading workbench...</p>}>
        <WorkbenchPanels
          source={diagnostics}
          onHighlight={setHighlight}
          theme={colorScheme}
          className="flex-1"
        />
      </Suspense>
    </div>
  )

  // The terminal keeps its place in the tree in both views, so switching never restarts the app.
  return (
    <div className="@container">
      <div
        className={cn(
          "flex flex-col overflow-hidden",
          !embedded && "rounded-xl border border-slate-200 dark:border-slate-800",
          panelsBeside && "@3xl:flex-row"
        )}
        style={{ backgroundColor: theme.background }}
      >
        <div
          className={cn("relative min-w-0 overflow-hidden", className, panelsBeside && "@3xl:h-[30rem]! @3xl:flex-1")}
          style={style}
        >
          {!embedded && (
            <div className="flex items-center gap-2 border-b border-slate-200 bg-slate-100 px-4 py-1.5 dark:border-[#1e1e1e] dark:bg-[#2d2d2d]">
              <div className="flex flex-1 gap-1.5">
                <div className="h-3 w-3 rounded-full border border-[#e0443e] bg-[#ff5f56]" />
                <div className="h-3 w-3 rounded-full border border-[#dea123] bg-[#ffbd2e]" />
                <div className="h-3 w-3 rounded-full border border-[#1aab29] bg-[#27c93f]" />
              </div>
              <div className="hidden text-center font-sans text-xs font-medium text-slate-500 select-none sm:block">
                RazorConsole
              </div>
              <div className="flex flex-1 justify-end">
                <ViewSwitch view={showWorkbench ? "workbench" : "preview"} onChange={changeView} />
              </div>
            </div>
          )}

          {status.state === "connecting" && (
            <div className="absolute inset-0 z-10 flex items-center justify-center bg-slate-900/50 text-white">
              Loading preview...
            </div>
          )}
          <TerminalView
            id={elementId}
            transport={transport}
            theme={theme}
            highlight={showWorkbench ? highlight : null}
            onStatus={setStatus}
            style={{
              backgroundColor: theme.background,
              height: embedded ? "100%" : "calc(100% - 48px)",
              width: "calc(100% - 24px)",
              margin: "auto",
              padding: "12px 0",
            }}
          />
        </div>

        {panelsHost ? createPortal(panels, panelsHost) : panels}
      </div>
    </div>
  )
}

const views: { id: PreviewView; label: string }[] = [
  { id: "preview", label: "Preview" },
  { id: "workbench", label: "Workbench" },
]

export function ViewSwitch({ view, onChange }: { view: PreviewView; onChange: (view: PreviewView) => void }) {
  return (
    <div role="group" aria-label="View" className="flex rounded-md bg-slate-200 p-0.5 text-xs font-medium dark:bg-[#1e1e1e]">
      {views.map(({ id, label }) => (
        <button
          key={id}
          type="button"
          data-view={id}
          aria-pressed={view === id}
          // The terminal keeps the keyboard when the view is switched with the mouse.
          onMouseDown={event => event.preventDefault()}
          onClick={() => onChange(id)}
          className={cn(
            "cursor-pointer rounded px-2 py-0.5",
            view === id
              ? "bg-white text-slate-900 dark:bg-slate-700 dark:text-slate-50"
              : "text-slate-600 hover:text-slate-900 dark:text-slate-400 dark:hover:text-slate-100"
          )}
        >
          {label}
        </button>
      ))}
    </div>
  )
}
