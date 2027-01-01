import { useEffect, useState } from "react"
import type { DiagnosticsSource } from "../diagnostics"
import { PanelMessage } from "./shared"

export function ScreenshotPanel({ source }: { source: DiagnosticsSource }) {
  const [url, setUrl] = useState<string>()
  const [error, setError] = useState<string>()

  useEffect(() => () => {
    if (url) URL.revokeObjectURL(url)
  }, [url])

  async function take() {
    try {
      const svg = await source.screenshot()
      setUrl(URL.createObjectURL(new Blob([svg], { type: "image/svg+xml" })))
      setError(undefined)
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : String(reason))
    }
  }

  return (
    <>
      <div className="rcw-row">
        <button type="button" className="rcw-button" onClick={take}>
          Take screenshot
        </button>
        {url && (
          <a className="rcw-button" href={url} download="screen.svg">
            Download SVG
          </a>
        )}
      </div>
      {error && <PanelMessage error={error} />}
      {url ? (
        <img className="rcw-screenshot" src={url} alt="The app's screen" />
      ) : (
        !error && <PanelMessage>The image keeps its text, so it can be selected and searched.</PanelMessage>
      )}
    </>
  )
}
