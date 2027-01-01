import { readResponse } from "@razorconsole/workbench"
import type { DiagnosticsSource, TerminalSink, TerminalTransport } from "@razorconsole/workbench"
import type { WasmExports } from "razor-console"

declare global {
  interface Window {
    /** Called by the WASM host's main.js with the ANSI output of each frame. */
    razorConsoleTerminal?: { write: (instanceId: string, text: string) => void }
  }
}

const sinks = new Map<string, TerminalSink>()
let wasmExportsPromise: Promise<WasmExports> | null = null

async function getWasmExports(): Promise<WasmExports> {
  if (wasmExportsPromise === null) {
    window.razorConsoleTerminal = {
      write: (instanceId, text) => sinks.get(instanceId)?.write(text),
    }
    wasmExportsPromise = import("razor-console").then(module => module.createRuntimeAndGetExports())
  }
  return wasmExportsPromise
}

/** Runs one of the website's components in the page's .NET runtime and connects it to a terminal. */
export function createWasmTransport(instanceId: string, componentId: string): TerminalTransport {
  return {
    async connect(sink, { cols, rows }) {
      const { Registry } = await getWasmExports()

      // Before registering: the first frame can be written while the component is being registered.
      sinks.set(instanceId, sink)
      await Registry.RegisterComponent(instanceId, componentId, cols, rows)

      return {
        input: data => Registry.HandleTerminalInput(instanceId, data),
        resize: async size => Registry.HandleResize(instanceId, size.cols, size.rows),
        close: async () => {
          // A newer terminal may have taken over this instance; closing the old one must not stop it.
          if (sinks.get(instanceId) !== sink) return
          sinks.delete(instanceId)
          await Registry.UnregisterComponent(instanceId)
        },
      }
    },
  }
}

/** Reads the diagnostics of a component that a transport with the same instance ID runs. */
export function createWasmDiagnostics(instanceId: string): DiagnosticsSource {
  function required(answer: string | null): string {
    if (answer === null) throw new Error("The preview is not running.")
    return answer
  }

  return {
    async query(method, params) {
      const { Registry } = await getWasmExports()
      return readResponse(required(await Registry.QueryDiagnostics(instanceId, method, JSON.stringify(params))))
    },
    async screenshot() {
      const { Registry } = await getWasmExports()
      return required(await Registry.Screenshot(instanceId))
    },
  }
}
