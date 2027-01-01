import { useCallback, useEffect } from "react"
import type { CellRect, DiagnosticsSource, TreeNode } from "../diagnostics"
import { formatRect } from "./format"
import { PanelMessage } from "./shared"
import { usePolling } from "./usePolling"

type Highlight = (rect: CellRect | null) => void

const OPEN_LEVELS = 5

export function TreePanel({ source, onHighlight }: { source: DiagnosticsSource; onHighlight: Highlight }) {
  const read = useCallback(() => source.query("tree", {}).then(result => result.root ?? null), [source])
  const { data: root, error } = usePolling(read, 500)
  useEffect(() => () => onHighlight(null), [onHighlight])

  if (error) return <PanelMessage error={error} />
  if (root === undefined) return <PanelMessage>Reading the tree…</PanelMessage>
  if (root === null) return <PanelMessage>Nothing is rendered.</PanelMessage>

  return (
    <div className="rcw-tree" role="group" aria-label="Component tree">
      <Node node={root} level={0} onHighlight={onHighlight} />
    </div>
  )
}

function Node({ node, level, onHighlight }: { node: TreeNode; level: number; onHighlight: Highlight }) {
  // Razor's whitespace between elements is a text node of its own.
  const children = (node.children ?? []).filter(child => child.kind !== "text" || child.text?.trim())
  const label = (
    <span
      className="rcw-node"
      data-path={node.path}
      onPointerEnter={() => onHighlight(node.rect ?? null)}
      onPointerLeave={() => onHighlight(null)}
    >
      <NodeLabel node={node} />
    </span>
  )

  if (children.length === 0) return <div className="rcw-leaf">{label}</div>

  return (
    <details open={level < OPEN_LEVELS}>
      <summary>{label}</summary>
      {children.map(child => (
        <Node key={child.id ?? child.path} node={child} level={level + 1} onHighlight={onHighlight} />
      ))}
    </details>
  )
}

function NodeLabel({ node }: { node: TreeNode }) {
  if (node.kind === "text") return <span className="rcw-text">“{node.text}”</span>
  const attributes = Object.entries(node.attributes ?? {})
  return (
    <>
      <code className="rcw-strong">{node.tag ?? node.kind}</code>
      {node.hook && <code> hook={node.hook}</code>}
      {node.key && <code> key={node.key}</code>}
      {node.focused && <span className="rcw-badge">focused</span>}
      {attributes.length > 0 && (
        <span className="rcw-muted"> {attributes.map(([name, value]) => `${name}="${value ?? ""}"`).join(" ")}</span>
      )}
      {node.text && <span className="rcw-text"> “{node.text}”</span>}
      {node.rect && <span className="rcw-muted"> {formatRect(node.rect)}</span>}
    </>
  )
}
