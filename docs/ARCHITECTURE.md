# Architecture

TidyUpMyFiles is one repository with a macOS app, a Windows app and test cases both share.

```
macos/        the Swift package (see below)
windows/      the Windows app (.NET 10, see below)
shared/fixtures/   rule and engine test cases both apps run so they behave the same
docs/         user guide and references
.github/      workflows: ci-macos.yml and ci-windows.yml (tests) and release.yml (manual release of both apps)
```

The macOS app is a Swift package with three products and one test target.
```
macos/Sources/TidyUpMyFilesCore/    engine and services, no UI
  Model/       rules, conditions, file kinds, YAML coding
  Engine/      file facts, rule matching, name tokens, path safety
  Execution/   actions, activity store and log files, undo, preview checks, the organizer
  Watch/       FSEvents watcher and the watch service
  Storage/     rules and settings files, ready-made rules
  Trash/       Smart Trash
  AI/          optional suggestion providers
  MCP/         Model Context Protocol server for AI agents (`tidyup mcp`)
macos/Sources/TidyUpMyFilesApp/     SwiftUI menu bar app and main window
macos/Sources/TidyUpMyFilesCLI/     the `tidyup` command
macos/Tests/TidyUpMyFilesCoreTests/ unit and integration tests (temporary folders and a fake Trash only)
macos/Resources/                    Info.plist for the app bundle
macos/scripts/build-app.sh          builds the universal app bundle (with tidyup inside)
macos/scripts/make-dmg.sh           packs the release DMG, command line archive and checksums
macos/scripts/next-version.sh       next version from Conventional Commits (used by the release workflow)
macos/scripts/release-notes.sh      release notes from Conventional Commits
macos/scripts/render-homebrew.sh    Homebrew formula and cask for a release
```

The Windows app is a .NET 10 solution (`windows/TidyUpMyFiles.slnx`) with the same layers:
```
windows/src/TidyUpMyFiles.Core/     engine and services, no UI (same folders as the Swift Core)
  Model/ Engine/ Execution/ Watch/ Storage/ Trash/ AI/ Mcp/
  Platform/    Windows specifics: Recycle Bin, tags and alternate streams, property store,
               shortcuts, Credential Manager, PowerShell runner
windows/src/TidyUpMyFiles.App/      WPF tray app and main window (`AppModel` holds the state)
windows/src/TidyUpMyFiles.Cli/      `tidyup.exe`, including `tidyup.exe mcp`
windows/tests/                      xUnit tests (temporary folders and a fake Recycle Bin only)
windows/scripts/publish.ps1         self-contained single-file zips for win-x64 and win-arm64, with SHA256SUMS.txt
```
NuGet packages are pinned exactly (`windows/Directory.Packages.props`) with committed `packages.lock.json`
files, and CI restores with `--locked-mode`.

## How a file is handled

1. **Watch.** The folder watcher hears about new or changed items. Unfinished downloads (`.crdownload`,
   `.download`, `.part`, `.tmp`) and files that are still growing are skipped until they have been
   unchanged for 2 seconds.
2. **Read facts.** Only the details a rule needs are read: name and size always; Spotlight data, photo
   dates, text contents and duplicate checks only when a condition asks for them.
3. **Match.** The rule engine checks the folder's rules top to bottom and plans the steps of the first
   match (more with `continue_matching`).
4. **Preview or act.** Preview rules queue the plan for approval, with predicted name clashes and new
   folders. Live rules run it through the action executor.
5. **Record.** Every step is written to an SQLite activity store with what's needed to undo it, and to a
   monthly text log (`~/Library/Logs/TidyUpMyFiles/` on macOS, `%LOCALAPPDATA%\TidyUpMyFiles\Logs\` on Windows).

## Safety model

- **Never deletes.** Removal always means the Trash. Replacing a file needs `allow_overwrite` on the rule,
  and the replaced file goes to the Trash too.
- **Everything is undoable.** Moves, renames, tags, colors and Trash steps store their undo data; a whole
  run can be undone at once.
- **Off-limits places.** (Windows: the Windows folder, Program Files, ProgramData, `AppData`, drive roots, `$Recycle.Bin`, `.git` folders and installed apps.) A safety guard refuses system folders (`/System`, `/Library`, `/usr`,
  `/Applications` and similar), `~/Library`, anything inside a `.git` folder and app bundles, whatever a
  rule or an AI suggestion says. A folder is never moved, copied or packed into itself.
- **Preview first.** New rules start in preview mode; scanning never moves anything.
- **Opt-in power.** Shell scripts and Shortcuts are off until turned on in Settings.
- **Private AI.** AI is off by default, only for allowed folders, sends names and metadata unless a
  folder is opted in for contents, and every suggestion waits for approval. API keys stay in the Keychain.

## Where things are stored

On macOS:

| What | Where |
| --- | --- |
| Rules | `~/Library/Application Support/TidyUpMyFiles/rules.yaml` |
| Settings (no secrets) | `~/Library/Application Support/TidyUpMyFiles/settings.yaml` |
| Activity and undo data | `~/Library/Application Support/TidyUpMyFiles/activity.sqlite` |
| Readable activity logs | `~/Library/Logs/TidyUpMyFiles/activity-YYYY-MM.log` |
| AI API keys | login Keychain, service "TidyUpMyFiles AI" |

On Windows the same files are kept in:

| What | Where |
| --- | --- |
| Rules, settings, activity and undo data | `%APPDATA%\TidyUpMyFiles\` (`rules.yaml`, `settings.yaml`, `activity.sqlite`) |
| Readable activity logs | `%LOCALAPPDATA%\TidyUpMyFiles\Logs\activity-YYYY-MM.log` |
| AI API keys | Windows Credential Manager, target `TidyUpMyFiles AI/<provider>` |
| Tags and colours Explorer can't hold | NTFS alternate streams `TidyUpMyFiles.Tags` and `TidyUpMyFiles.Color` on the file |
| Launch at login | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, value `TidyUpMyFiles` |

## Permissions

- **Desktop, Documents, Downloads**: macOS asks the first time the app reads them.
- **Full Disk Access**: only for Smart Trash (reading `~/.Trash`) and, on some macOS versions, for undoing
  a move to the Trash. System Settings → Privacy & Security → Full Disk Access.
- **Launch at login** uses `SMAppService` and works only when running from `TidyUpMyFiles.app`.
- **Windows:** no special permission is needed; the app runs as you, and `app.manifest` makes long paths work.
  Files on a drive without a Recycle Bin can't be trashed, so those steps fail safely. A file another
  program has locked is retried later. Because the build is unsigned, SmartScreen asks once.
- **Windows installer** (`windows/installer`, WiX 7): a per-user MSI in `%LOCALAPPDATA%\Programs\TidyUpMyFiles`
  with a Start menu shortcut and `tidyup` on the user PATH. Before files are replaced or removed it runs
  `TidyUpMyFiles.exe --quit` (update) or `--uninstall` (which also removes that copy's Run value). Both set a
  named event for the program folder (`QuitSignal`), so every copy running from it quits like Quit in the tray
  menu, and wait for them. `%APPDATA%\TidyUpMyFiles` is kept.

## Automation hooks

- `TidyUpMyFilesApp --screenshot shot.png` opens the main window without taking focus, saves a picture
  and quits (the watcher stays off). `TIDYUP_START_SECTION` (overview, rules, preview, activity,
  smartTrash, ai, general) picks the screen; with `preview` it runs a read-only simulation.
  `TIDYUP_SHOT_DELAY=<seconds>` changes when the picture is taken.
  `TIDYUP_APPEARANCE=light` or `dark` forces that look instead of following the system.
- `TIDYUP_SHOT_SCENE` (with `--screenshot`) stages states for documentation pictures, such as
  `rule-editor`, `rules-folder`, `report`, `menu`, `ai-suggestions`, `preview-folded`.
- The Windows app takes the same switch and variables: `TidyUpMyFiles.exe --screenshot shot.png`. It exits
  with 1 instead of saving an empty picture when Windows draws nothing (a locked or disconnected session).
  Its scenes so far: `rule-editor` (`TIDYUP_SHOT_RULE` picks the rule), `rule-live`, `rules-folder`, `report`,
  `ai-suggestions` and `tidy-explained`.
- `TIDYUP_DEMO_HOME` and `TIDYUP_HOME`: see [CLI.md](CLI.md#environment).
- AI agents connect through `tidyup mcp`: see [MCP.md](MCP.md). Rule changes they make are saved to
  `rules.yaml`, and the running app reloads the file when it changes outside the app.
