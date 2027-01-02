import { test } from "node:test"
import assert from "node:assert/strict"
import { attachCopyShortcuts } from "../src/copyShortcuts.ts"

const CTRL_C = { type: "keydown", keyCode: 67, ctrlKey: true, shiftKey: false, altKey: false, metaKey: false, repeat: false }
const CTRL_SHIFT_C = { ...CTRL_C, shiftKey: true }

function open(platform: string, { selected = false, copies = true } = {}) {
  let handler: (event: KeyboardEvent) => boolean = () => true
  const state = { selected, copied: 0 }
  attachCopyShortcuts(
    {
      attachCustomKeyEventHandler(value) { handler = value },
      hasSelection: () => state.selected,
      clearSelection() { state.selected = false },
    },
    platform,
    () => {
      if (copies) state.copied++
      return copies
    },
  )
  return {
    state,
    /** Who gets the key: the app, or nobody else when it was used to copy. */
    press(event: typeof CTRL_C) {
      let prevented = false
      const toApp = handler({ ...event, preventDefault() { prevented = true } } as unknown as KeyboardEvent)
      assert.equal(prevented, !toApp, "the browser's own shortcut is prevented exactly when the key is used here")
      return toApp ? "app" : "copy"
    },
  }
}

test("on Windows, Ctrl+C copies and clears a selection, and the next one reaches the app", () => {
  const terminal = open("Win32", { selected: true })
  assert.equal(terminal.press(CTRL_C), "copy")
  assert.deepEqual(terminal.state, { selected: false, copied: 1 })
  assert.equal(terminal.press(CTRL_C), "app")
  assert.equal(terminal.state.copied, 1)
})

test("holding Ctrl+C after a copy does not reach the app", () => {
  const terminal = open("Win32", { selected: true })
  terminal.press(CTRL_C)
  assert.equal(terminal.press({ ...CTRL_C, repeat: true }), "copy")
  assert.equal(terminal.state.copied, 1)
  assert.equal(terminal.press(CTRL_C), "app")
  assert.equal(terminal.press({ ...CTRL_C, repeat: true }), "app")
})

test("the selection stays when the browser refuses to copy", () => {
  const terminal = open("Win32", { selected: true, copies: false })
  assert.equal(terminal.press(CTRL_C), "copy")
  assert.equal(terminal.state.selected, true)
})

test("on Linux, Ctrl+C reaches the app even with a selection", () => {
  const terminal = open("Linux x86_64", { selected: true })
  assert.equal(terminal.press(CTRL_C), "app")
  assert.deepEqual(terminal.state, { selected: true, copied: 0 })
})

for (const platform of ["Win32", "Linux x86_64"]) {
  test(`Ctrl+Shift+C copies and keeps the selection on ${platform}`, () => {
    const terminal = open(platform, { selected: true })
    assert.equal(terminal.press(CTRL_SHIFT_C), "copy")
    assert.deepEqual(terminal.state, { selected: true, copied: 1 })
  })

  test(`Ctrl+Shift+C without a selection copies nothing on ${platform}`, () => {
    const terminal = open(platform)
    assert.equal(terminal.press(CTRL_SHIFT_C), "copy")
    assert.equal(terminal.state.copied, 0)
  })
}

test("macOS is unchanged", () => {
  const terminal = open("MacIntel", { selected: true })
  for (const event of [CTRL_C, CTRL_SHIFT_C, { ...CTRL_C, ctrlKey: false, metaKey: true }]) {
    assert.equal(terminal.press(event), "app")
  }
  assert.deepEqual(terminal.state, { selected: true, copied: 0 })
})

test("other keys are left to the terminal", () => {
  const terminal = open("Win32", { selected: true })
  for (const event of [
    { ...CTRL_C, keyCode: 86 },
    { ...CTRL_C, ctrlKey: false },
    { ...CTRL_C, altKey: true },
    { ...CTRL_C, type: "keyup" },
  ]) {
    assert.equal(terminal.press(event), "app")
  }
  assert.equal(terminal.state.copied, 0)
})
