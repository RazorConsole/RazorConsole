import { StrictMode } from "react"
import { createRoot } from "react-dom/client"
import { App } from "./App"
import { HostClient } from "./host"
import "./devui.css"

const token = new URLSearchParams(location.search).get("t") ?? ""
const host = new HostClient(`ws://${location.host}`, token)

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <App host={host} />
  </StrictMode>
)
