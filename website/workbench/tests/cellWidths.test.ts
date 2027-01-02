import assert from "node:assert/strict"
import { test } from "node:test"
import graphemes from "@xterm/addon-unicode-graphemes"
import headless from "@xterm/headless"
import { applyCellWidths } from "../src/cellWidths"

async function width(text: string): Promise<number> {
  const terminal = new headless.Terminal({ cols: 20, rows: 2, allowProposedApi: true })
  applyCellWidths(terminal, new graphemes.UnicodeGraphemesAddon())
  await new Promise<void>(resolve => terminal.write(text, resolve))
  return terminal.buffer.active.cursorX
}

// The widths that RazorConsole's layout gives these, from Segment.CellCount.
const cases: [name: string, width: number, texts: string[]][] = [
  ["emoji", 2, ["😀", "🚀", "✅"]],
  // One of every range that the add-on's tables lack.
  ["newer emoji", 2, [
    "🛜", "🟰", "🥹", "🧌", "🩵", "🩻", "🪇", "🪏", "🪩", "🪷", "🫅", "🫎", "🫗", "🫟", "🫠", "🫡", "🫩", "🫰", "🫸",
  ]],
  ["emoji with U+FE0F", 2, ["✌️", "❤️", "☎️", "ℹ️", "1️⃣"]],
  ["symbols without U+FE0F", 1, ["✌", "❤", "☎", "ℹ"]],
  ["emoji sequences", 2, ["👍🏽", "🫱🏽‍🫲🏻", "👨‍👩‍👧", "🏳️‍🌈", "🇩🇪"]],
  ["text", 1, ["a", "é", "e\u0301", "│"]],
  ["East Asian text", 2, ["工", "한"]],
]

for (const [name, expected, texts] of cases) {
  test(`${name}: ${expected} cells each`, async () => {
    for (const text of texts) assert.equal(await width(text), expected, text)
  })
}
