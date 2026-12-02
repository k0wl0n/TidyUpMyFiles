---
name: release-check
description: Check TidyUpMyFiles is ready to publish or release — build, tests, safety promises, docs, changelog and repository hygiene, for both the macOS and Windows apps. Use before tagging a release or when asked "is it ready?".
---

# Release check

Report each item as passed or failed, in plain words, for **both apps**. If a toolchain isn't available
(Swift on Windows, .NET on a Mac), say "CI only" and point to the CI run instead of guessing.

1. **Build and test**
   - macOS (in `macos/`): `swift build` finishes with no warnings; `swift test` passes;
     `./scripts/build-app.sh` builds `build/TidyUpMyFiles.app` with `tidyup` inside it, and
     `codesign --verify --deep build/TidyUpMyFiles.app` succeeds.
   - Windows (in `windows/`): `dotnet restore --locked-mode`, `dotnet build -c Release` (warnings are
     errors) and `dotnet test -c Release` pass. `$env:VERSION = "0.0.0-local"; ./scripts/publish.ps1` makes
     the `x64` and `arm64` MSIs and zips and `SHA256SUMS.txt` in `windows/artifacts` (git-ignored; delete it
     afterwards). `./scripts/test-installer.ps1 -Msi artifacts/TidyUpMyFiles-0.0.0-local-windows-x64.msi`
     installs, checks and uninstalls it (CI also runs it with `-WhileRunning`). Run `TidyUpMyFiles.exe` from
     the zip with `TIDYUP_DEMO_HOME` set and check the tray icon appears.
2. **Safety promises** (read the code paths that changed since the last release, in both apps):
   nothing deletes permanently (a drive without a Recycle Bin fails the step), every new action stores undo
   data, `SafetyGuard` still refuses system folders, `~/Library` or `AppData`, `.git` and apps, and new
   rules start in preview mode.
3. **MCP server:** macOS `printf '%s\n' '{"jsonrpc":"2.0","id":1,"method":"tools/list"}' | build/tidyup mcp`
   lists the tools; Windows `'{"jsonrpc":"2.0","id":1,"method":"tools/list"}' | tidyup.exe mcp` does too.
4. **Docs:** README links and images resolve (`.github/assets/` only), `docs/` pages match the behaviour
   on both systems, and `CHANGELOG.md` has an entry under a new version heading with today's date.
5. **Dependencies:** versions in `macos/Package.swift` are exact and `macos/Package.resolved` is committed;
   `windows/Directory.Packages.props` versions are exact (`[x.y.z]`) and every `packages.lock.json` is
   committed; every action in `.github/workflows` is pinned to a full SHA; the Dependabot cooldown is
   still 7 days.
6. **Repository:** `git status` is clean, and nothing ignored by `.gitignore` is tracked
   (`git ls-files -ci --exclude-standard` prints nothing).

To ship the Mac app outside your own Mac, sign and notarize as described in README.md (Build from source).
The Windows zips are unsigned; the README explains the SmartScreen warning.
