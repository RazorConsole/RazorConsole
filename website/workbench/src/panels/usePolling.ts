import { useEffect, useMemo, useState } from "react"

export type Polled<T> = { data?: T; error?: string }

/**
 * Calls `read` again and again while the component is mounted and the page is visible. A call starts only after the
 * one before it finished. `read` must be stable between renders; a new one starts over.
 */
export function usePolling<T>(read: () => Promise<T>, intervalMs: number): Polled<T> {
  const [state, setState] = useState<Polled<T>>({})

  useEffect(() => {
    let stopped = false
    let timer: ReturnType<typeof setTimeout> | undefined
    let last: string | undefined

    async function poll() {
      if (!document.hidden) {
        try {
          const data = await read()
          if (stopped) return
          // Most polls find nothing new, and then nothing has to render.
          const json = JSON.stringify(data)
          if (json !== last) {
            last = json
            setState({ data })
          }
        } catch (error) {
          if (stopped) return
          last = undefined
          setState(previous => ({ ...previous, error: error instanceof Error ? error.message : String(error) }))
        }
      }
      if (!stopped) timer = setTimeout(poll, intervalMs)
    }

    void poll()
    return () => {
      stopped = true
      clearTimeout(timer)
    }
  }, [read, intervalMs])

  return state
}

type Page<T> = { items: T[]; next: number }

/** Reads a log that grows, page by page, and keeps its last `keep` entries. */
export function useLog<T>(readPage: (since: number | undefined) => Promise<Page<T>>, intervalMs: number, keep = 500): Polled<T[]> {
  const read = useMemo(() => createReader(readPage, keep), [readPage, keep])
  return usePolling(read, intervalMs)
}

export function createReader<T>(readPage: (since: number | undefined) => Promise<Page<T>>, keep: number): () => Promise<T[]> {
  let items: T[] = []
  let next: number | undefined
  let reading: Promise<T[]> | undefined

  async function readNext() {
    try {
      const page = await readPage(next)
      next = page.next
      if (page.items.length > 0) items = [...items, ...page.items].slice(-keep)
      return items
    } finally {
      reading = undefined
    }
  }

  // Callers at the same time share one page; two reads from the same position would add it twice.
  return () => (reading ??= readNext())
}
