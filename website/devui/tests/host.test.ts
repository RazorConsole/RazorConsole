import assert from "node:assert/strict"
import { test } from "node:test"
import { Mirror } from "../src/host.ts"

/** The parts of a WebSocket that a mirror uses. */
class FakeSocket {
  static readonly all: FakeSocket[] = []
  readyState = 1
  sent: string[] = []
  onmessage: ((event: { data: string }) => void) | null = null
  onclose: (() => void) | null = null

  constructor() {
    FakeSocket.all.push(this)
  }

  send(data: string) {
    this.sent.push(data)
  }

  close() {
    this.readyState = 3
    this.onclose?.()
  }

  receive(message: unknown) {
    this.onmessage?.({ data: JSON.stringify(message) })
  }
}

function start() {
  FakeSocket.all.length = 0
  const log: string[] = []
  const sink = {
    write: (data: string | Uint8Array) => log.push(`write ${data}`),
    resize: ({ cols, rows }: { cols: number; rows: number }) => log.push(`size ${cols}x${rows}`),
  }
  const mirror = new Mirror(sink, () => new FakeSocket() as unknown as WebSocket, 1)
  return { log, connecting: mirror.start() }
}

const screen = { type: "screen", cols: 80, rows: 24, data: "first" }
const pause = () => new Promise(resolve => setTimeout(resolve, 20))

test("a mirror sets the size before it draws the screen, and then appends output", async () => {
  const { log, connecting } = start()
  FakeSocket.all[0].receive(screen)
  const connection = await connecting
  FakeSocket.all[0].receive({ type: "output", data: "more" })

  assert.deepEqual(log, ["size 80x24", "write first", "write more"])

  await connection.input("x")
  await connection.input("")
  assert.deepEqual(FakeSocket.all[0].sent, ["x"], "the idle marker is not input for the app")
})

test("a mirror connects again after the connection is lost, until it is closed", async () => {
  const { log, connecting } = start()
  FakeSocket.all[0].receive(screen)
  const connection = await connecting

  FakeSocket.all[0].close()
  await pause()
  assert.equal(FakeSocket.all.length, 2)
  FakeSocket.all[1].receive({ ...screen, data: "again" })
  assert.equal(log.at(-1), "write again")

  await connection.close()
  await pause()
  assert.equal(FakeSocket.all.length, 2)
})

test("a mirror of an app that cannot report its screen fails and does not try again", async () => {
  const { connecting } = start()
  FakeSocket.all[0].receive({ type: "unavailable" })
  FakeSocket.all[0].close()

  await assert.rejects(connecting, /cannot show its screen/)
  await pause()
  assert.equal(FakeSocket.all.length, 1)
})
