@AGENTS.md

## Claude Code

- Project skills are in `.claude/skills/` (add a ready-made rule, add a condition or action, check a
  release, tidy with the MCP tools). Use them for those jobs.
- To try the MCP server from this checkout: `cd macos && swift build --product tidyup`,
  then, still in `macos/`, run `claude mcp add tidyup-dev -e TIDYUP_DEMO_HOME=/tmp/tidyup-demo -- "$(swift build --show-bin-path)/tidyup" mcp`.
  The demo home keeps real files out of reach while testing.
- On Windows, try the MCP server the same way from `windows/`: `dotnet build src/TidyUpMyFiles.Cli -c Release`, then
  `claude mcp add tidyup-dev -e TIDYUP_DEMO_HOME=$env:TEMP\tidyup-demo -- <path to>\tidyup.exe mcp`
  (the exe is under `src\TidyUpMyFiles.Cli\bin\Release\net10.0-windows10.0.19041.0\`).
