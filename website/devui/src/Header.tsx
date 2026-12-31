import type { Theme } from "./useTheme"

const labels: Record<Theme, string> = { system: "System", light: "Light", dark: "Dark" }

/** The brand of razorconsole.com, a way to its docs, and the theme. */
export function Header({ theme, onCycleTheme }: { theme: Theme; onCycleTheme: () => void }) {
  return (
    <header className="devui-header">
      <span className="devui-logo" aria-hidden="true" />
      <h1>RazorConsole</h1>
      <span className="devui-product">Workbench</span>
      <a href="https://razorconsole.com/blog/cli/#workbench" target="_blank" rel="noreferrer">
        Docs
      </a>
      <button type="button" className="devui-button devui-ghost" aria-label={`Theme: ${labels[theme]}`} title="Change the theme" onClick={onCycleTheme}>
        <ThemeIcon theme={theme} />
        {labels[theme]}
      </button>
    </header>
  )
}

function ThemeIcon({ theme }: { theme: Theme }) {
  return (
    <svg viewBox="0 0 24 24" aria-hidden="true">
      {theme === "system" && <path d="M4 3h16a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2zM8 21h8M12 17v4" />}
      {theme === "light" && (
        <path d="M12 8a4 4 0 1 0 0 8 4 4 0 0 0 0-8zM12 2v2M12 20v2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M2 12h2M20 12h2M4.9 19.1l1.4-1.4M17.7 6.3l1.4-1.4" />
      )}
      {theme === "dark" && <path d="M12 3a6 6 0 0 0 9 9 9 9 0 1 1-9-9z" />}
    </svg>
  )
}
