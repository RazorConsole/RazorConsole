import { useCallback, useEffect, useState, useSyncExternalStore } from "react"

export type Theme = "system" | "light" | "dark"

const themes: Theme[] = ["system", "light", "dark"]
const STORAGE_KEY = "razorconsole-theme"
const query = matchMedia("(prefers-color-scheme: dark)")

function subscribe(onChange: () => void): () => void {
  query.addEventListener("change", onChange)
  return () => query.removeEventListener("change", onChange)
}

/** The theme the user picked, the colors it means now, and the step to the next theme. */
export function useTheme(): { theme: Theme; scheme: "light" | "dark"; cycle: () => void } {
  const [theme, setTheme] = useState<Theme>(() => themes.find(name => name === localStorage.getItem(STORAGE_KEY)) ?? "system")
  const system = useSyncExternalStore(subscribe, () => (query.matches ? "dark" : "light"))

  useEffect(() => {
    document.documentElement.dataset.theme = theme
    localStorage.setItem(STORAGE_KEY, theme)
  }, [theme])

  const cycle = useCallback(() => setTheme(current => themes[(themes.indexOf(current) + 1) % themes.length]), [])
  return { theme, scheme: theme === "system" ? system : theme, cycle }
}
