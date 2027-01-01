# Architecture diagrams

The Mermaid `.mmd` files in this directory are the editable sources. Their SVG
counterparts are generated and committed so the diagrams render in GitHub Markdown
without requiring a local Mermaid installation. Update the source and SVG together
when architecture or schema changes.

## Regenerate SVGs

Use Node.js and Mermaid CLI 11.12.0. Install the CLI outside the application
projects so it does not affect their dependencies. With a supported Chromium
browser already installed, you can skip Puppeteer's browser download. Provide an
optional Puppeteer config with `executablePath` pointing to the existing Chrome or
Chromium executable. For example, on Windows PowerShell from the repository root:

```powershell
$env:PUPPETEER_SKIP_DOWNLOAD = 'true'
$tools = Join-Path $env:TEMP 'candleforge-mermaid-tools'
npm install --prefix $tools --no-audit --no-fund @mermaid-js/mermaid-cli@11.12.0
$puppeteerConfig = Join-Path $tools 'puppeteer.json'
@{ executablePath = 'C:/Program Files/Google/Chrome/Application/chrome.exe' } |
    ConvertTo-Json | Set-Content $puppeteerConfig
$cli = Join-Path $tools 'node_modules/.bin/mmdc.cmd'
foreach ($source in Get-ChildItem docs/diagrams/*.mmd) {
    & $cli -i $source.FullName -o ($source.FullName -replace '\.mmd$', '.svg') `
        -c docs/diagrams/mermaid.config.json -p $puppeteerConfig -b white
    if ($LASTEXITCODE -ne 0) { throw "Diagram render failed: $($source.Name)" }
}
```

Adjust the browser path for your machine. On Linux/macOS, use `mmdc` from the
installed CLI's `node_modules/.bin` directory with the same arguments for each
source. If using the bundled Chromium installation, omit `-p` and follow the CLI's
browser-installation requirements.

Review generated SVGs at a readable scale, check source-to-image links, and review
schema changes against Flyway migrations before committing both files. See the
[architecture guide](../architecture.md) and [database schema](../database-schema.md).
