import { useCallback, useRef } from "react"
import type { DiagnosticsSource, Stats } from "../diagnostics"
import { PanelMessage } from "./shared"
import { usePolling } from "./usePolling"

type Sample = { stats: Stats; previous?: Stats }

export function StatsPanel({ source }: { source: DiagnosticsSource }) {
  const previous = useRef<Stats>(undefined)
  const read = useCallback(async (): Promise<Sample> => {
    const stats = await source.query("stats", {})
    const sample = { stats, previous: previous.current }
    previous.current = stats
    return sample
  }, [source])
  const { data, error } = usePolling(read, 1000)

  if (error) return <PanelMessage error={error} />
  if (!data) return <PanelMessage>Reading the statistics…</PanelMessage>

  const { stats } = data
  const rows: [string, number | undefined, string][] = [
    ["Renders", stats.frames, "component trees delivered to the display"],
    ["Layouts", stats.layouts, "trees laid out; a render replaced before it is painted is not"],
    ["Frames", stats.presented, "screens written to the terminal, animation repaints included"],
  ]
  return (
    <table className="rcw-stats">
      <thead>
        <tr>
          <th scope="col">Count</th>
          <th scope="col">Total</th>
          <th scope="col">Per second</th>
        </tr>
      </thead>
      <tbody>
        {rows.map(([name, total, description]) => (
          <tr key={name}>
            <th scope="row">
              {name}
              <div className="rcw-muted">{description}</div>
            </th>
            <td>{total ?? "unknown"}</td>
            <td>{rate(name, data)}</td>
          </tr>
        ))}
      </tbody>
      <tfoot>
        <tr>
          <th scope="row">Uptime</th>
          <td colSpan={2}>{Math.round(stats.uptimeMs / 1000)} s</td>
        </tr>
      </tfoot>
    </table>
  )
}

const fields = { Renders: "frames", Layouts: "layouts", Frames: "presented" } as const

function rate(name: string, { stats, previous }: Sample): string {
  const field = fields[name as keyof typeof fields]
  const now = stats[field]
  const before = previous?.[field]
  // The first sample has nothing to compare with, and a restarted app counts from zero again.
  if (now === undefined || before === undefined || !previous || stats.uptimeMs <= previous.uptimeMs) return "–"
  return ((Math.max(0, now - before) * 1000) / (stats.uptimeMs - previous.uptimeMs)).toFixed(1)
}
