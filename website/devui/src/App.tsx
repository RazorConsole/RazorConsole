import { useCallback, useEffect, useMemo, useState } from "react"
import { usePolling } from "@razorconsole/workbench/polling"
import { Header } from "./Header"
import { SessionView } from "./SessionView"
import type { HostClient, RunningApp, Session } from "./host"
import { useTheme } from "./useTheme"

const POLL_MS = 1000
const APPS_POLL_MS = 2000
const ATTACH_TIMEOUT_MS = 5000

/** All sessions of the session host, and the one that is selected. */
export function App({ host }: { host: HostClient }) {
  const list = usePolling(useCallback(async () => (await host.request("session.list", {})).sessions, [host]), POLL_MS)
  const [selected, select] = useSelection()
  const { theme, scheme, cycle } = useTheme()
  const sessions = list.data ?? []
  const session = sessions.find(({ name }) => name === selected) ?? sessions[0]

  useEffect(() => {
    document.title = session ? `${session.name} · RazorConsole Workbench` : "RazorConsole Workbench"
  }, [session])

  return (
    <div className="devui">
      <Header theme={theme} onCycleTheme={cycle} />
      <aside>
        <nav aria-labelledby="sessions">
          <h2 id="sessions">Sessions</h2>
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
        <RunningApps host={host} onAttached={select} />
      </aside>
      <main>
        {list.error && (
          <p className="devui-banner" role="alert">
            The session host is not reachable. It stops on its own when it has no sessions. A new one has a new address:{" "}
            <code>razorconsole host status</code> prints it.
          </p>
        )}
        {session ? (
          <SessionView key={session.name} host={host} session={session} scheme={scheme} />
        ) : (
          list.data && !list.error && (
            <div className="devui-empty devui-start">
              <h2>No sessions yet</h2>
              <p>Run an app and it shows up here:</p>
              <code>razorconsole dev --project ./MyApp</code>
            </div>
          )
        )}
      </main>
    </div>
  )
}

/** The running apps that no session shows yet, such as one started with `dotnet run` or from an IDE. */
function RunningApps({ host, onAttached }: { host: HostClient; onAttached: (session: string) => void }) {
  const apps = usePolling(useCallback(async () => (await host.request("host.apps", { check: false })).apps, [host]), APPS_POLL_MS)
  const [attaching, setAttaching] = useState<number>()
  const [error, setError] = useState<string>()
  const others = apps.data?.filter(app => !app.session) ?? []

  async function attach({ pid }: RunningApp) {
    setAttaching(pid)
    setError(undefined)
    try {
      onAttached((await host.request("session.attach", { pid, timeoutMs: ATTACH_TIMEOUT_MS })).name)
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason))
    } finally {
      setAttaching(undefined)
    }
  }

  if (others.length === 0 && !error) return null
  return (
    <nav aria-labelledby="running-apps">
      <h2 id="running-apps">Other running apps</h2>
      {others.map(app => (
        <button
          key={app.pid}
          type="button"
          data-app={app.pid}
          disabled={attaching !== undefined}
          title={[app.directory, `started ${new Date(app.startedAt).toLocaleString()}`].filter(Boolean).join("\n")}
          onClick={() => attach(app)}
        >
          <span className="devui-dot" />
          <span className="devui-name">{app.name ?? "app"}</span>
          <span className="devui-muted">{attaching === app.pid ? "attaching…" : `pid ${app.pid}`}</span>
        </button>
      ))}
      {error && (
        <p className="devui-muted" role="alert">
          {error}
        </p>
      )}
    </nav>
  )
}

function describe(session: Session): string {
  const state = session.exited
    ? session.exitCode === undefined
      ? "exited"
      : `exited ${session.exitCode}`
    : session.kind === "attach"
      ? `pid ${session.pid}`
      : `${session.width}×${session.height}`
  return [state, session.framework].filter(Boolean).join(" · ")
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
