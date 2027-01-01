import assert from "node:assert/strict"
import { test } from "node:test"
import xterm from "@xterm/headless"
import { ignoreQueries } from "../src/WebTerminal.ts"

const { Terminal } = xterm

async function answers(mirror: boolean, output: string): Promise<string> {
  const terminal = new Terminal({ allowProposedApi: true })
  if (mirror) ignoreQueries(terminal as never)
  let sent = ""
  terminal.onData(data => (sent += data))
  await new Promise<void>(resolve => terminal.write(output, resolve))
  return sent
}

test("a mirror does not answer an app that asks about its terminal", async () => {
  const queries = "\x1b[c\x1b[>c\x1b[5n\x1b[6n\x1b[?6n\x1b[?2026$p\x1bP$qm\x1b\\"

  assert.notEqual(await answers(false, queries), "", "a terminal of its own answers")
  assert.equal(await answers(true, queries), "")
})
