# Changelog

All notable changes are listed here. The format follows [Keep a Changelog](https://keepachangelog.com).
Each release's notes on [GitHub Releases](../../releases) are generated from the commits and are the full record.

## [Unreleased]

## [0.3.0] - 2026-12-09

### Rules

- On a folder's page, tick several ready-made rules (or **Select All**) and add them in one click; they start
  in preview mode. Rules already in the folder show **Added here**.
- **Make All Live** turns all of a folder's previewing rules live at once, after asking first. It's in the bar at
  the bottom of the folder's page, in each rule's editor, and in the right-click menu of the folder and its rules.
  Turned-off rules stay as they are.
- Fixed (Windows): opening another rule no longer turns the rule you just made live back to preview. The editor
  now says changes are saved as you make them.
- Ready-made rule cards are tidier. On a folder's page they leave out that folder. Paths in your home folder are
  shortened (`Documents/PDF`), and the "In …" chips, the page title and the Add buttons use folder names. The
  full text shows on hover.

### Windows version

- TidyUpMyFiles now runs on Windows 10 and 11 as a tray app with the same screens, rules, Preview, undo,
  Smart Trash (on the Recycle Bin), AI suggestions and settings as the Mac app. `tidyup.exe` and the MCP
  server come with it.
- Downloads are an MSI installer and a zip for each of x64 and Arm64, with checksums and build provenance.
  They are not signed yet, so Windows SmartScreen asks once: **More info**, then **Run anyway**.
- The installer needs no admin rights (it installs for you only, in `%LOCALAPPDATA%\Programs`), adds a Start
  menu entry and puts `tidyup` on your PATH. Uninstalling from Settings → Apps closes the app and removes it,
  its Start menu entry and start-at-sign-in, and keeps your rules and history. A newer version replaces the old.
- Rules files are shared with the Mac. Shortcuts steps are skipped on Windows, shell steps use PowerShell
  (`$env:TIDYUP_FILE`), colour labels show only inside TidyUpMyFiles, and tags appear in Explorer's Tags column.
- A drive without a Recycle Bin fails the Trash step instead of deleting anything.
- Demo mode (`TIDYUP_DEMO_HOME`) only works inside its demo folder: real folders can't be watched or used as
  destinations there.
- Paths are shown as full Windows paths (`C:\Users\you\Downloads`, `D:\Photos`) and say Recycle Bin instead
  of Trash. Ready-made rule cards keep them short (`Documents\PDF`) and show the full path on hover. rules.yaml still stores `~\Downloads` so it stays portable,
  and Mac files with `/` still load unchanged.
- Watching a folder that is already watched selects it instead of adding it twice; a rules file that lists a
  folder twice shows a warning instead of being merged quietly.
- The big Scan button looks and moves like the Mac one: it slowly breathes while it waits (not while busy, not
  when everything is tidy, and never when Windows "Animation effects" is off) and shows a progress ring while
  working. Section icons are larger rounded tiles like the Mac's, and the app icon is sharp at small sizes.

## [0.2.0] - 2026-11-27

### Changed

- The ready-made "Old installers" rule now also catches `.exe`, `.msi` and `.msix` files, so the Mac and
  Windows apps offer the same rule. The "Screenshots" rule already matches Windows' `Screenshot …` names.
- `.exe`, `.msi`, `.msix`, `.appx` and `.appinstaller` files now count as installers, so a rules file shared
  with Windows sorts them the same way.
- New look in plain macOS grays that follows the system's light or dark mode, with colour only for
  actions (the system accent colour), done (green) and information (teal). It replaces the violet-teal
  gradient, which was always dark.

### Added

- Rules per watched folder with nested AND / OR / NOT conditions and ordered actions: move, copy,
  rename with tokens, tags, color labels, zip, unzip, alias, Shortcuts, Trash, open and opt-in shell scripts.
- Ready-made rules that can be added to any folder; each card shows where it is already used.
- One-button Overview: Scan looks first, See results opens Preview, then Undo.
- Preview showing every file's from → to, name clashes and new folders before anything runs.
- Activity log grouped by run, monthly text logs, CSV export and one-click Undo.
- Real-time folder watching that waits for downloads to finish.
- Smart Trash, optional AI suggestions (local or bring your own key), YAML import/export and the
  `tidyup` command.
- MCP server (`tidyup mcp`) so AI agents can list rules, simulate, tidy, undo and add ready-made rules;
  `tidyup` now ships inside the app.
- The app reloads its rules when they are changed outside it, such as by `tidyup` or an AI agent.
- `AGENTS.md`, `CLAUDE.md` and project skills for coding agents.
- Release workflow: DMG, Windows zips and command line downloads with checksums and build provenance, and a Homebrew
  formula and cask.

### Fixed

- A folder is never moved, copied or packed into itself; AI suggestions only cover files.
- Big Preview lists fold once the scan results arrive.
