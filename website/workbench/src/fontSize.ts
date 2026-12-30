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
