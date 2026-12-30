import { useEffect, useMemo, useState } from "react"
import { TerminalView, terminalThemes } from "@razorconsole/workbench"
import type { TerminalStatus } from "@razorconsole/workbench"
import { createWasmTransport } from "@/lib/wasmTerminal"
import { useResolvedTheme } from "@/hooks/useTheme"

interface XTermPreviewProps {
  elementId: string
  componentId?: string
  embedded?: boolean
  className?: string
  style?: React.CSSProperties
}

export default function XTermPreview({
  elementId,
  componentId = elementId,
  embedded = false,
  className = "",
  style,
}: XTermPreviewProps) {
  const [status, setStatus] = useState<TerminalStatus>({ state: "connecting" })
  const [isMounted, setIsMounted] = useState(false)
  const theme = terminalThemes[useResolvedTheme() === "dark" ? "dark" : "light"]
  const transport = useMemo(
    () => createWasmTransport(elementId, componentId),
    [elementId, componentId]
  )

  useEffect(() => {
    setIsMounted(true)
  }, [])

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

  return (
    <div
      className={`relative overflow-hidden ${embedded ? "" : "rounded-xl border border-slate-200 dark:border-slate-800"} ${className}`}
      style={{
        backgroundColor: theme.background,
        ...style,
      }}
    >
      {!embedded && (
        <div className="flex items-center gap-2 border-b border-slate-200 bg-slate-100 px-4 py-2 dark:border-[#1e1e1e] dark:bg-[#2d2d2d]">
          <div className="flex gap-1.5">
            <div className="h-3 w-3 rounded-full border border-[#e0443e] bg-[#ff5f56]" />
            <div className="h-3 w-3 rounded-full border border-[#dea123] bg-[#ffbd2e]" />
            <div className="h-3 w-3 rounded-full border border-[#1aab29] bg-[#27c93f]" />
          </div>
          <div className="flex-1 text-center font-sans text-xs font-medium text-slate-500 select-none">
            RazorConsole
          </div>
          <div className="w-12" />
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
  )
}
