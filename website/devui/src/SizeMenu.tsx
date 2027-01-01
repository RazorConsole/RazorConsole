import { useEffect, useRef, useState } from "react"
import type { FormEvent } from "react"
import type { TerminalSize } from "@razorconsole/workbench"

const presets: TerminalSize[] = [
  { cols: 80, rows: 24 },
  { cols: 120, rows: 30 },
  { cols: 160, rows: 45 },
]
const MAX_CELLS = 500

type Props = {
  size: TerminalSize
  /** The size that fills the page's terminal; null while it is not shown. */
  sizeToFill: () => TerminalSize | null
  onResize: (size: TerminalSize) => void
}

/** The terminal's size, which opens a menu to change it for the app. */
export function SizeMenu({ size, sizeToFill, onResize }: Props) {
  const [open, setOpen] = useState(false)
  const root = useRef<HTMLDivElement>(null)
  const trigger = useRef<HTMLButtonElement>(null)

  useEffect(() => {
    if (!open) return
    root.current?.querySelector<HTMLElement>(".devui-menu button")?.focus()
    const onPointerDown = (event: PointerEvent) => {
      if (!root.current?.contains(event.target as Node)) setOpen(false)
    }
    // Captured, because the terminal keeps pointer events to itself.
    document.addEventListener("pointerdown", onPointerDown, true)
    return () => document.removeEventListener("pointerdown", onPointerDown, true)
  }, [open])

  function close() {
    setOpen(false)
    trigger.current?.focus()
  }

  function apply(next: TerminalSize | null) {
    close()
    if (next && (next.cols !== size.cols || next.rows !== size.rows)) onResize(next)
  }

  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = new FormData(event.currentTarget)
    apply({ cols: Number(form.get("cols")), rows: Number(form.get("rows")) })
  }

  return (
    <div ref={root} className="devui-size" onKeyDown={event => event.key === "Escape" && close()}>
      <button ref={trigger} type="button" aria-expanded={open} title="Change the terminal's size" onClick={() => setOpen(!open)}>
        {size.cols}×{size.rows}
        <svg viewBox="0 0 24 24" aria-hidden="true">
          <path d="m6 9 6 6 6-6" />
        </svg>
      </button>
      {open && (
        <div className="devui-menu" role="group" aria-label="Terminal size">
          <button type="button" onClick={() => apply(sizeToFill())}>
            Fit to window
          </button>
          {presets.map(preset => (
            <button
              key={preset.cols}
              type="button"
              aria-pressed={preset.cols === size.cols && preset.rows === size.rows}
              onClick={() => apply(preset)}
            >
              {preset.cols}×{preset.rows}
            </button>
          ))}
          <form onSubmit={submit}>
            <input name="cols" type="number" min={1} max={MAX_CELLS} required defaultValue={size.cols} aria-label="Columns" />
            ×
            <input name="rows" type="number" min={1} max={MAX_CELLS} required defaultValue={size.rows} aria-label="Rows" />
            <button type="submit">Apply</button>
          </form>
        </div>
      )}
    </div>
  )
}
