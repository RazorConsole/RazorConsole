import assert from "node:assert/strict"
import { test } from "node:test"
import { MAX_FONT_SIZE, MIN_FONT_SIZE, fitCells, fitFontSize } from "../src/fontSize.ts"

test("scales to the tighter side, rounded down to half pixels", () => {
  assert.equal(fitFontSize(14, { width: 800, height: 400 }, { width: 400, height: 400 }), 7)
  assert.equal(fitFontSize(14, { width: 800, height: 400 }, { width: 1600, height: 500 }), 17.5)
  assert.equal(fitFontSize(14, { width: 800, height: 400 }, { width: 790, height: 400 }), 13.5)
})

test("stays within the size limits", () => {
  assert.equal(fitFontSize(14, { width: 800, height: 400 }, { width: 10, height: 10 }), MIN_FONT_SIZE)
  assert.equal(fitFontSize(14, { width: 80, height: 40 }, { width: 8000, height: 4000 }), MAX_FONT_SIZE)
})

test("keeps the size while the terminal is hidden", () => {
  assert.equal(fitFontSize(14, { width: 800, height: 400 }, { width: 0, height: 0 }), 14)
  assert.equal(fitFontSize(14, { width: 0, height: 0 }, { width: 800, height: 400 }), 14)
})

test("counts the cells that fill the space at a font size", () => {
  const grid = { cols: 80, rows: 24 }
  const screen = { width: 400, height: 240 }
  assert.deepEqual(fitCells(10, 10, grid, screen, { width: 806, height: 505 }), { cols: 161, rows: 50 })
  assert.deepEqual(fitCells(20, 10, grid, screen, { width: 806, height: 505 }), { cols: 80, rows: 25 })
  assert.equal(fitCells(10, 10, grid, screen, { width: 0, height: 0 }), null)
})
