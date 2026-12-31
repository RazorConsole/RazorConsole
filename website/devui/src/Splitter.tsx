import type { KeyboardEvent, PointerEvent } from "react"
import { DEFAULT_SPLIT, MAX_SPLIT, MIN_SPLIT } from "./useSplit"

const STEP = 2

/** The bar between the terminal and the panels: drag it, move it with the arrow keys, or double-click to reset it. */
export function Splitter({ split, onChange }: { split: number; onChange: (percent: number) => void }) {
  function drag(event: PointerEvent<HTMLDivElement>) {
    if (!event.currentTarget.hasPointerCapture(event.pointerId)) return
    const box = event.currentTarget.parentElement!.getBoundingClientRect()
    onChange(((event.clientX - box.left) / box.width) * 100)
  }

  function move(event: KeyboardEvent) {
    const target = { ArrowLeft: split - STEP, ArrowRight: split + STEP, Home: MIN_SPLIT, End: MAX_SPLIT }[event.key]
    if (target === undefined) return
    event.preventDefault()
    onChange(target)
  }

  return (
    <div
      className="devui-splitter"
      role="separator"
      aria-label="Resize the panels"
      aria-orientation="vertical"
      aria-valuemin={MIN_SPLIT}
      aria-valuemax={MAX_SPLIT}
      aria-valuenow={Math.round(split)}
      tabIndex={0}
      onPointerDown={event => event.currentTarget.setPointerCapture(event.pointerId)}
      onPointerMove={drag}
      onDoubleClick={() => onChange(DEFAULT_SPLIT)}
      onKeyDown={move}
    />
  )
}
