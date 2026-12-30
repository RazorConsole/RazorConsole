import { useSearchParams } from "react-router"
import CodeBlock from "@/components/ui/CodeBlock"
import XTermPreview from "@/components/components/XTermPreview"
import type { PreviewView } from "@/components/components/XTermPreview"
import type { ComponentInfo } from "@/types/components/componentInfo"

const examples = import.meta.glob("../../../../src/RazorConsole.Website/Components/*.razor", {
  query: "?raw",
  import: "default",
  eager: true,
}) as Record<string, string>

export function ComponentPreview({ component }: { component: ComponentInfo }) {
  // In the URL, so a link can open the workbench: /components/textinput/?view=workbench
  const [searchParams, setSearchParams] = useSearchParams()
  const view = searchParams.get("view") === "workbench" ? "workbench" : "preview"

  function changeView(next: PreviewView) {
    setSearchParams(
      params => {
        if (next === "workbench") params.set("view", next)
        else params.delete("view")
        return params
      },
      { replace: true, preventScrollReset: true }
    )
  }

  const exampleFilename = component.examples[0]
  const examplePath = `../../../../src/RazorConsole.Website/Components/${exampleFilename}`
  const code = examples[examplePath] || `Example not found: ${examplePath}`

  return (
    <div key={component.name} className="group relative my-4 flex flex-col space-y-4">
      <XTermPreview
        elementId={component.name}
        className="h-[300px]"
        style={{ height: component.previewHeight }}
        view={view}
        onViewChange={changeView}
      />

      <div className="flex flex-col space-y-4">
        <div className="w-full [&_pre]:my-0 [&_pre]:max-h-[300px] [&_pre]:overflow-auto">
          <CodeBlock code={code} language="razor" showCopy={true} />
        </div>
      </div>
    </div>
  )
}
