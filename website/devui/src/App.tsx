import { useCallback, useEffect, useMemo, useState } from "react"
import { usePolling } from "@razorconsole/workbench/polling"
import { SessionView } from "./SessionView"
import type { HostClient, Session } from "./host"

const POLL_MS = 1000

/** All sessions of the session host, and the one that is selected. */
export function App({ host }: { host: HostClient }) {
  const list = usePolling(useCallback(async () => (await host.request("session.list", {})).sessions, [host]), POLL_MS)
  const [selected, select] = useSelection()
  const sessions = list.data ?? []
  const session = sessions.find(({ name }) => name === selected) ?? sessions[0]

  useEffect(() => {
    document.title = session ? `${session.name} · RazorConsole dev UI` : "RazorConsole dev UI"
  }, [session])

  return (
    <div className="devui">
      <aside>
        <h1>RazorConsole</h1>
        <nav aria-label="Sessions">
          {sessions.map(item => (
            <button
              key={item.name}
              type="button"
              data-session={item.name}
              aria-current={item === session}
              onClick={() => select(item.name)}
            >
              <span className="devui-dot" data-state={item.exited ? "exited" : "running"} />
              <span className="devui-name">{item.name}</span>
              <span className="devui-muted">{describe(item)}</span>
            </button>
          ))}
        </nav>
      </aside>
      <main>
        {list.error && (
          <p className="devui-banner" role="alert">
            The session host is not reachable. It stops on its own when it has no sessions. A new one has a new address:{" "}
            <code>razorconsole host status</code> prints it.
          </p>
        )}
        {session ? (
          <SessionView key={session.name} host={host} session={session} />
        ) : (
          list.data && !list.error && (
            <p className="devui-empty">
              No sessions. Start one with <code>razorconsole start --project ./MyApp</code>.
            </p>
          )
        )}
      </main>
    </div>
  )
}

function describe(session: Session): string {
  if (session.exited) return session.exitCode === undefined ? "exited" : `exited ${session.exitCode}`
  return session.kind === "attach" ? `pid ${session.pid}` : `${session.width}×${session.height}`
}

/** The selected session is the address's fragment, so the address that `start` prints opens its session. */
function useSelection(): [string, (name: string) => void] {
  const [hash, setHash] = useState(location.hash)
  useEffect(() => {
    const update = () => setHash(location.hash)
    addEventListener("hashchange", update)
    return () => removeEventListener("hashchange", update)
  }, [])
  const name = useMemo(() => {
    try {
      return decodeURIComponent(hash.slice(1))
    } catch {
      return ""
    }
  }, [hash])
  return [name, next => (location.hash = encodeURIComponent(next))]
}
