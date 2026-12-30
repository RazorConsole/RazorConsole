import assert from "node:assert/strict"
import test from "node:test"
import { DiagnosticsError, readResponse } from "../src/diagnostics"
import { describe } from "../src/panels/format"
import { createReader } from "../src/panels/usePolling"

test("a log reader continues from the last page and keeps the newest entries", async () => {
  const pages = [
    { items: [1, 2, 3], next: 4 },
    { items: [], next: 4 },
    { items: [4, 5], next: 6 },
  ]
  const asked: (number | undefined)[] = []
  const read = createReader(async since => {
    asked.push(since)
    return pages[asked.length - 1]
  }, 4)

  assert.deepEqual(await Promise.all([read(), read()]), [[1, 2, 3], [1, 2, 3]])
  assert.deepEqual(await read(), [1, 2, 3])
  assert.deepEqual(await read(), [2, 3, 4, 5])
  assert.deepEqual(asked, [undefined, 4, 4])
})

test("a response's error is thrown with its code", () => {
  assert.deepEqual(readResponse('{"id":1,"result":{"frame":2}}'), { frame: 2 })
  assert.throws(
    () => readResponse('{"id":1,"error":{"code":"element_not_found","message":"No node matches."}}'),
    (error: unknown) => error instanceof DiagnosticsError && error.code === "element_not_found"
  )
})

test("input events are described in one line", () => {
  const event = { seq: 1, time: "", source: "browser", frame: 1 } as const
  assert.equal(describe({ ...event, kind: "key", key: "Ctrl+C" }), "Ctrl+C")
  assert.equal(describe({ ...event, kind: "text", text: "a\n" }), '"a\\n"')
  assert.equal(
    describe({ ...event, kind: "mouse", mouse: { kind: "wheel", x: 3, y: 4, deltaY: -3, modifiers: ["ctrl"] } }),
    "ctrl+wheel up at 3,4"
  )
})
