import { useEffect, useState } from "react"

const STORAGE_KEY = "razorconsole-split"
export const DEFAULT_SPLIT = 60
export const MIN_SPLIT = 30
export const MAX_SPLIT = 75

const clamp = (percent: number) => Math.min(MAX_SPLIT, Math.max(MIN_SPLIT, percent))

/** How much of the width the terminal takes, in percent. The browser remembers it. */
export function useSplit(): [number, (percent: number) => void] {
  const [split, setSplit] = useState(() => clamp(Number(localStorage.getItem(STORAGE_KEY)) || DEFAULT_SPLIT))
  useEffect(() => localStorage.setItem(STORAGE_KEY, String(split)), [split])
  return [split, percent => setSplit(clamp(percent))]
}
