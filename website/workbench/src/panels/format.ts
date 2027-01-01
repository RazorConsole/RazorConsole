import type { CellRect, InputEvent } from "../diagnostics"

export function formatTime(time: string): string {
  return new Date(time).toLocaleTimeString(undefined, { hour12: false }) + "." + time.slice(20, 23).padEnd(3, "0")
}

export function formatRect(rect: CellRect): string {
  return `${rect.left},${rect.top} ${rect.width}×${rect.height}`
}

export function newestFirst<T>(entries: T[]): T[] {
  return [...entries].reverse()
}

export function describe({ key, text, mouse }: InputEvent): string {
  if (mouse) {
    const action = [...(mouse.modifiers ?? []), mouse.kind].join("+")
    const detail = mouse.deltaY !== undefined ? (mouse.deltaY < 0 ? "up" : "down") : mouse.button
    return `${action} ${detail ?? ""} at ${mouse.x},${mouse.y}`
  }
  return text !== undefined ? JSON.stringify(text) : (key ?? "")
}
