export const MIN_FONT_SIZE = 4
export const MAX_FONT_SIZE = 32

type Box = { width: number; height: number }

/**
 * The font size, in half pixels, at which a screen measured as `screen` at `current` fits in `available`.
 * Returns `current` while either has no size (a hidden element).
 */
export function fitFontSize(current: number, screen: Box, available: Box): number {
  if (screen.width <= 0 || screen.height <= 0 || available.width <= 0 || available.height <= 0) {
    return current
  }

  const scale = Math.min(available.width / screen.width, available.height / screen.height)
  const size = Math.floor(current * scale * 2) / 2
  return Math.min(MAX_FONT_SIZE, Math.max(MIN_FONT_SIZE, size))
}

type Grid = { cols: number; rows: number }

/**
 * The columns and rows that fill `available` at the font size `wanted`, when a screen of `grid` cells measures `screen`
 * at `current`. Returns null while either has no size (a hidden element).
 */
export function fitCells(wanted: number, current: number, grid: Grid, screen: Box, available: Box): Grid | null {
  if (screen.width <= 0 || screen.height <= 0 || available.width <= 0 || available.height <= 0) return null
  const scale = wanted / current
  return {
    cols: Math.max(1, Math.floor((available.width * grid.cols) / (screen.width * scale))),
    rows: Math.max(1, Math.floor((available.height * grid.rows) / (screen.height * scale))),
  }
}
