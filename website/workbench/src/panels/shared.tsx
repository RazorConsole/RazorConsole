export function PanelMessage({ error, children }: { error?: string; children?: string }) {
  return error ? (
    <p className="rcw-message rcw-error" role="alert">
      {error}
    </p>
  ) : (
    <p className="rcw-message">{children}</p>
  )
}
