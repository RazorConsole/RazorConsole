import { defineConfig } from "vite"

// The CLI embeds dist/ (see src/RazorConsole.Cli/RazorConsole.Cli.csproj) and serves it at the root.
export default defineConfig({
  esbuild: { jsx: "automatic" },
  build: { target: "es2022", chunkSizeWarningLimit: 700 },
})
