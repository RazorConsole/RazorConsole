import type { ITheme } from "@xterm/xterm"

const shared: ITheme = {
  red: "#cd3131",
  green: "#0dbc79",
  yellow: "#e5e510",
  blue: "#2472c8",
  magenta: "#bc3fbc",
  cyan: "#11a8cd",
  white: "#e5e5e5",
  brightBlack: "#666666",
  brightRed: "#cd3131",
  brightGreen: "#14ce96",
  brightYellow: "#f5f543",
  brightBlue: "#3b8eea",
  brightMagenta: "#d670d6",
  brightCyan: "#29b8db",
  brightWhite: "#a8a8a8",
}

export const terminalThemes = {
  light: {
    ...shared,
    background: "#fafafa",
    foreground: "#383a42",
    cursor: "#383a42",
    selectionBackground: "rgba(0, 0, 0, 0.15)",
    black: "#383a42",
  },
  dark: {
    ...shared,
    background: "#1e1e1e",
    foreground: "#cccccc",
    cursor: "#ffffff",
    selectionBackground: "rgba(255, 255, 255, 0.15)",
    black: "#000000",
  },
} satisfies Record<string, ITheme>
