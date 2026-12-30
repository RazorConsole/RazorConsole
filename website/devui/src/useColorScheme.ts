import { useSyncExternalStore } from "react"

const query = matchMedia("(prefers-color-scheme: dark)")

function subscribe(onChange: () => void): () => void {
  query.addEventListener("change", onChange)
  return () => query.removeEventListener("change", onChange)
}

export function useColorScheme(): "light" | "dark" {
  return useSyncExternalStore(subscribe, () => (query.matches ? "dark" : "light"))
}
