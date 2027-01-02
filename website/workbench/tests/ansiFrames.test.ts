import assert from "node:assert/strict"
import { readFileSync } from "node:fs"
import { test } from "node:test"
import graphemes from "@xterm/addon-unicode-graphemes"
import headless from "@xterm/headless"
import type { IBufferCell, Terminal } from "@xterm/headless"
import { applyCellWidths } from "../src/cellWidths"

type Fixture = { cols: number; rows: number; frames: { ansi: string; rows: string[][] }[] }

// Written by WebTerminalFixtureTests in src/RazorConsole.Tests, which checks the same frames against its emulator.
const fixture = JSON.parse(
  readFileSync(new URL("./fixtures/ansi-frames.json", import.meta.url), "utf8")
) as Fixture

function color(kind: { isDefault: boolean; isRgb: boolean }, value: number): string {
  if (kind.isDefault) return "default"
  return kind.isRgb ? `#${value.toString(16).toUpperCase().padStart(6, "0")}` : `palette(${value})`
}

function describe(cell: IBufferCell): string {
  const foreground = color({ isDefault: cell.isFgDefault(), isRgb: cell.isFgRGB() }, cell.getFgColor())
  const background = color({ isDefault: cell.isBgDefault(), isRgb: cell.isBgRGB() }, cell.getBgColor())
  const decorations = [
    cell.isBold(), cell.isDim(), cell.isItalic(), cell.isUnderline(), cell.isInverse(), cell.isInvisible(),
    cell.isBlink(), 0, cell.isStrikethrough(),
  ].reduce<number>((flags, isSet, bit) => (isSet ? flags | (1 << bit) : flags), 0)
  return `${cell.getChars() || " "}|${foreground},${background},${decorations}`
}

function screen(terminal: Terminal): string[][] {
  return Array.from({ length: terminal.rows }, (_, y) => {
    const line = terminal.buffer.active.getLine(terminal.buffer.active.viewportY + y)!
    const cells = Array.from({ length: terminal.cols }, (_, x) => line.getCell(x)!)
    // The second half of a wide grapheme has no width.
    return cells.filter(cell => cell.getWidth() > 0).map(describe)
  })
}

test("xterm.js shows every frame as the .NET emulator does", async () => {
  const terminal = new headless.Terminal({
    cols: fixture.cols,
    rows: fixture.rows,
    allowProposedApi: true,
    convertEol: true,
  })
  applyCellWidths(terminal, new graphemes.UnicodeGraphemesAddon())

  assert.ok(fixture.frames.length > 0)
  for (const [index, frame] of fixture.frames.entries()) {
    await new Promise<void>(resolve => terminal.write(frame.ansi, resolve))
    assert.deepEqual(screen(terminal), frame.rows, `frame ${index}`)
  }
})
