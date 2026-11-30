# TidyUpMyFiles for Windows Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A Windows version of TidyUpMyFiles in C# with every feature of the macOS app (tray app, `tidyup.exe`, MCP server), living in the same repository and reading the same `rules.yaml` format.

**Architecture:** The repo splits into `macos/` (the existing Swift package, moved unchanged) and `windows/` (a .NET solution with the same three products: `TidyUpMyFiles.Core` library, `tidyup` CLI, WPF tray app). The C# Core mirrors the Swift Core type for type and file for file, so each Swift file has one C# counterpart. Platform differences live only in `windows/src/TidyUpMyFiles.Core/Platform/`. Shared golden fixtures in `shared/fixtures/` keep the two rule engines behaving the same.

**Tech Stack:** .NET 10 (LTS), C# with nullable and warnings-as-errors, WPF with the built-in Fluent theme (`ThemeMode="System"`), WinForms `NotifyIcon` for the tray, xUnit, YamlDotNet, Microsoft.Data.Sqlite, UglyToad.PdfPig. Everything else comes from the .NET base library or Win32 calls (P/Invoke and COM).

**Spec:** The macOS app as it is at commit `6a4d7fa`. Its behaviour is described by `README.md`, `docs/RULES.md`, `docs/CLI.md`, `docs/MCP.md`, `docs/USER-GUIDE.md`, `docs/ARCHITECTURE.md` and the 92 tests in `Tests/TidyUpMyFilesCoreTests/`. When this plan says "port X.swift", the Swift file is the spec for that unit: same public types, members, messages and behaviour, with names changed to C# conventions (`undoLast()` → `UndoLast()`, `fileURL` → `FilePath`). URLs become `string` full paths.

## Global Constraints

- Safety rules from `AGENTS.md` apply unchanged. Nothing is deleted for good (removal means the Recycle Bin). Every action is undoable. Off-limits places are refused. Rules start in preview. Shell scripts are opt-in. AI is private. Tests touch only temporary folders.
- Target `net10.0-windows10.0.19041.0`, Windows 10 22H2 and Windows 11. Builds for `win-x64` and `win-arm64`.
- `dotnet build` must finish with **0 warnings** (`TreatWarningsAsErrors=true`, `Nullable=enable`, `AnalysisLevel=latest-recommended`).
- Dependencies use exact versions (`[x.y.z]`) in `windows/Directory.Packages.props`. Each one must be at least 7 days old when it is added. Lockfiles (`packages.lock.json`) are committed, and CI restores with `--locked-mode`. The only allowed packages are YamlDotNet, Microsoft.Data.Sqlite, UglyToad.PdfPig, xunit, xunit.runner.visualstudio and Microsoft.NET.Test.Sdk. Adding anything else needs approval from the project owner.
- The .NET SDK is pinned in `windows/global.json` (`rollForward: latestPatch`, `allowPrerelease: false`).
- Dependabot gets a `nuget` entry for `/windows` with `cooldown: { default-days: 7 }`. The `swift` entry's directory changes to `/macos`.
- Clean-room: write new code from the Swift sources and docs in this repo. Never copy code from other apps.
- The `rules.yaml` format stays the same on both systems. A file written on one system loads on the other. Windows-only values are additions to the format, never changes.
- Conventional Commits, lowercase and imperative. Don't push without asking.
- Text the person sees is short and plain. Reuse the Swift wording, and change only Mac words (Finder, Trash, Keychain) to the Windows ones (Explorer, Recycle Bin, Credential Manager).

## Mac → Windows decisions

Each task below implements the row it names. These are the "adapt it" choices. The person should review this table before Task 2 starts.

| macOS | Windows | Notes |
| --- | --- | --- |
| `~/Library/Application Support/TidyUpMyFiles/` (rules, settings, activity.sqlite) | `%APPDATA%\TidyUpMyFiles\` | Same file names. |
| `~/Library/Logs/TidyUpMyFiles/activity-YYYY-MM.log` | `%LOCALAPPDATA%\TidyUpMyFiles\Logs\` | Same line format. |
| `~` = home | `~` = `%USERPROFILE%`. Both `/` and `\` are accepted in YAML. `C:\…`, `D:/…` and `\\server\share\…` count as absolute. | `~/Downloads` works unchanged. |
| Trash (`FileManager.trashItem`) | Recycle Bin through `IFileOperation` with `FOFX_RECYCLEONDELETE`. `PostDeleteItem` gives the `$R…` path that undo needs. | Files on drives without a Recycle Bin (network shares, some USB sticks): the step **fails** with "this drive has no Recycle Bin". Never fall back to deleting. |
| Smart Trash reads `~/.Trash` | Lists the Recycle Bin through the shell folder `shell:RecycleBinFolder` (original path, date deleted, size). "Empty these" removes only the chosen items. | No Full Disk Access step is needed. |
| Finder tags (`add_tags`, `remove_tags`, `tag` condition) | Explorer "Tags" = the `System.Keywords` property (property store). For file types that can't hold it, the tags go in an NTFS alternate data stream `TidyUpMyFiles.Tags`, which the app and the `tag` condition read. | Undo restores the previous list. |
| Finder colour labels (`set_color`, `color`) | No Explorer equivalent. Stored in the alternate data stream `TidyUpMyFiles.Color` and shown in the app only. | Keeps YAML rules portable. The editor marks it "only TidyUpMyFiles sees this colour". |
| Spotlight `kMDItemWhereFroms` (`source_url`) | The `Zone.Identifier` stream (`HostUrl=`, `ReferrerUrl=`) that browsers write on downloads. | Same as the Swift `sourceURLs` list. |
| `kMDItemLastUsedDate` (`last_opened`) | NTFS last-access time. | If the volume has last-access updates turned off, the condition reads "unknown" and doesn't match. Same as Swift when the value is nil. |
| Date added (`added`) | Creation time. Windows has no "date added". Moving a file within a drive keeps it, and copying a file sets it to now. | Documented in RULES.md. |
| Photo date (`taken`, ImageIO EXIF) | `System.Photo.DateTaken` from the property store. | |
| `contents` (PDFKit, NSAttributedString) | `.txt`/code files read as text. PDF with PdfPig. `.docx` = unzip `word/document.xml` and take the text. `.rtf` = strip control words. | First 200 KB of text, as in Swift. |
| Finder alias (`alias`) | `.lnk` shortcut through `IShellLinkW` + `IPersistFile`. | Undo sends the `.lnk` to the Recycle Bin. |
| Apple Shortcuts (`shortcut`, "Allow Shortcuts") | **Not available on Windows.** The rule still loads. `tidyup validate` and the editor say "Shortcuts are a Mac feature; this step is skipped on Windows", and the step is logged as `skipped`. | Windows has no stable equivalent that can be called by name. |
| `shell` (`/bin/zsh`, `$TIDYUP_FILE`) | PowerShell: `pwsh.exe` if installed, otherwise `powershell.exe -NoProfile -ExecutionPolicy Bypass -Command`. The file path is in `$env:TIDYUP_FILE`. Still off until "Allow scripts" is on. | Rules written for zsh won't run unchanged. The docs say so. |
| `open` (`/usr/bin/open`) | `ShellExecuteEx` with the `open` verb. | |
| `archive` (`ditto -c -k`) | `System.IO.Compression.ZipFile`. | |
| `extract` (`ditto`/`tar`) | `ZipFile` for `.zip`. `System.Formats.Tar` (+ `GZipStream`) for `.tar`, `.tar.gz` and `.tgz`. Every entry path is checked to stay inside the destination. | |
| FSEvents | `FileSystemWatcher` per root (`IncludeSubdirectories` follows the folder setting, `InternalBufferSize = 64 KB`). On a buffer overflow, rescan the root. | The 2 s "stopped changing" rule and the partial-download list stay. Add `.crdownload`, `.part`, `.tmp`, `.download` and `.partial` (Edge). |
| Off-limits (`/System`, `/Library`, `/usr`, `/Applications`, `~/Library`, `.git`, `.app`) | `%WINDIR%`, `%ProgramFiles%`, `%ProgramFiles(x86)%`, `%ProgramData%`, `%USERPROFILE%\AppData`, the drive root itself, `$Recycle.Bin`, `System Volume Information`, any `.git` folder, and any folder that holds an `.exe` together with `.dll` files (an installed app). | A folder is never moved into itself. Paths compare case-insensitively after `Path.GetFullPath` and resolving symlinks and junctions. |
| File names (`/` and `:` replaced) | Also replace `\ * ? " < > \|` and control characters. Trim trailing dots and spaces. Prefix `_` to reserved names (`CON`, `PRN`, `AUX`, `NUL`, `COM1`–`COM9`, `LPT1`–`LPT9`, also with an extension). Use long-path aware APIs. | |
| Keychain service "TidyUpMyFiles AI" | Windows Credential Manager (`CredWriteW`/`CredReadW`, `CRED_TYPE_GENERIC`, target `TidyUpMyFiles AI/<provider>`). | |
| Menu bar extra + SwiftUI window | Tray icon (`NotifyIcon`) with the same menu. A WPF main window with the same sections: Overview, Rules, Preview, Activity, Smart Trash, AI, General. | Light and dark follow the system through WPF Fluent. |
| Launch at login (`SMAppService`) | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` value `TidyUpMyFiles`. | |
| Notifications | `NotifyIcon.ShowBalloonTip`, which Windows 10/11 show as a toast. | No extra package needed. |
| `.app` + DMG + Homebrew | Self-contained single-file `TidyUpMyFiles.exe` and `tidyup.exe` in a zip per architecture, with SHA-256 checksums and build provenance. Unsigned for now. | SmartScreen will warn. The README says how to get past the warning. |
| Unicode date patterns in tokens (`{added:yyyy-MM-dd}`) | Translated to .NET format strings by `DatePattern.ToDotNet` (`EEEE`→`dddd`, `EEE`→`ddd`, `a`→`tt`, quoting kept). | So rules give the same names on both systems. |
| File kinds | One extension table for both systems. Add `exe`, `msi`, `msix`, `appx` and `appinstaller` to `installer` in **Swift too**, so the golden fixtures agree. | |
| Templates | Same IDs. "Old installers" also matches `exe`/`msi`/`msix`. "Screenshots" also matches the Windows name `Screenshot YYYY-MM-DD HHMMSS.png`. Its default folder on Windows is `~/Pictures/Screenshots`. | |

## Review Focus

1. **A file on a drive without a Recycle Bin** (network share, exFAT stick). The `trash` step and `overwrite` must fail with a clear message and leave the file alone. They must never delete it. Test owned by Task 7.
2. **A file locked by another program** (open in Word, a download still being written). The move fails with "in use", gets logged as `failed`, and the watcher retries after the next change. The app doesn't crash. Test owned by Task 7 (open a `FileStream` with `FileShare.None` and try the move).
3. **A case-only rename** (`report.PDF` → `report.pdf`) on case-insensitive NTFS. It must rename. It must not count as a name clash or add " 2". Test owned by Task 7.
4. **Paths longer than 260 characters, or names with reserved words** (`CON.txt`, a trailing dot). Rename and move keep working and the names come out safe. Tests owned by Task 3 (sanitize) and Task 7 (move into a 300-character path).
5. **A rules.yaml written on macOS with `/Users/name/...` absolute paths or `shortcut` steps.** It loads without error. `tidyup validate` lists the Mac-only parts, and those folders or steps are skipped, not crashed on. Test owned by Task 2.

---

## Phase A: Repository and foundations

### Task 0: Split the repository into `macos/`, `windows/` and `shared/`

**Files:**
- Move (`git mv`): `Package.swift`, `Package.resolved`, `Sources/`, `Tests/`, `Resources/`, `scripts/` → `macos/…`
- Create: `shared/fixtures/README.md` (one paragraph: what the fixtures are for)
- Modify: `.github/workflows/ci.yml` → rename to `ci-macos.yml` with `working-directory: macos` and `paths: [macos/**, shared/**, .github/workflows/ci-macos.yml]`
- Modify: `.github/workflows/release.yml` (every `scripts/`, `build/` and `swift` call runs in `macos/`)
- Modify: `.github/dependabot.yml` (swift `directory: /macos`)
- Modify: `.gitignore` (`scripts/*` rules → `macos/scripts/*`; add `bin/`, `obj/`, `*.user`, `.vs/`, `windows/artifacts/`)
- Modify: `AGENTS.md`, `CLAUDE.md`, `CONTRIBUTING.md`, `README.md` (build commands start with `cd macos`), `docs/ARCHITECTURE.md` (new top-level layout), `.claude/skills/*/SKILL.md` (paths)

**Interfaces:**
- Produces: the folder layout every later task uses.

- [ ] **Step 1:** `git mv` the files above. Keep the history.
- [ ] **Step 2:** Update every path in the files listed above. Check that none were missed: `git grep -nE "(^|[^/])(Sources|Tests)/TidyUpMyFiles|scripts/(build-app|make-dmg|next-version|release-notes|render-homebrew)" -- ':!macos'`. Expected: only lines that already say `macos/…`.
- [ ] **Step 3:** Commit `chore: move the macos app into macos/ to make room for windows`.
- [ ] **Step 4:** Ask the person whether you may push a branch so `ci-macos` checks the Swift build. Swift can't build on this Windows machine. Expected: CI green. If it's red, fix the paths before going further.

### Task 1: .NET solution, pinned dependencies, Windows CI

**Files:**
- Create: `windows/global.json`, `windows/Directory.Build.props`, `windows/Directory.Packages.props`, `windows/nuget.config` (only nuget.org, with `<packageSourceMapping>`), `windows/TidyUpMyFiles.slnx`
- Create: `windows/src/TidyUpMyFiles.Core/TidyUpMyFiles.Core.csproj`, `windows/src/TidyUpMyFiles.Cli/TidyUpMyFiles.Cli.csproj` (`AssemblyName=tidyup`), `windows/src/TidyUpMyFiles.App/TidyUpMyFiles.App.csproj` (`UseWPF`, `UseWindowsForms`, `OutputType=WinExe`)
- Create: `windows/tests/TidyUpMyFiles.Core.Tests/TidyUpMyFiles.Core.Tests.csproj`, `windows/tests/TidyUpMyFiles.Core.Tests/SandboxTest.cs`
- Create: `.github/workflows/ci-windows.yml` (`runs-on: windows-2025`, pinned action SHAs as in `ci-macos.yml`, `actions/setup-dotnet` pinned by SHA with `global-json-file`, `dotnet restore --locked-mode`, `dotnet build -c Release --no-restore`, `dotnet test --no-build -c Release`, `paths: [windows/**, shared/**, .github/workflows/ci-windows.yml]`)
- Modify: `.github/dependabot.yml` (add `nuget`, `directory: /windows`, weekly, `cooldown: { default-days: 7 }`)

**Interfaces:**
- Produces: `abstract class SandboxTest : IDisposable` with `string Root`, `string Inbox`, `ActivityStore Store` (left null until Task 6), `SandboxTrash Trash` (Task 7), `string MakeFile(string name, string? folder = null, string contents = "hello")`. This ports `SandboxTestCase` in `macos/Tests/TidyUpMyFilesCoreTests/ExecutorTests.swift`. `Root` is `Path.GetTempPath()/TidyUpMyFilesTests-<guid>`, and `Dispose` deletes it.

- [ ] **Step 1:** Install the SDK: `winget install --exact --id Microsoft.DotNet.SDK.10`. Then run `dotnet --list-sdks`. Expected: one `10.0.x` line. Write that exact version into `global.json`.
- [ ] **Step 2:** For each allowed package, run `dotnet package search <id> --exact-match --format json`. Pick the newest stable version published at least 7 days ago, and write it as `[x.y.z]` in `Directory.Packages.props`. Put the chosen versions in the commit message.
- [ ] **Step 3:** Write the smoke test `SandboxTest_CreatesAndRemovesRoot`. It asserts that `Directory.Exists(Root)` is true inside the test and false after `Dispose()`.
- [ ] **Step 4:** Set `RestorePackagesWithLockFile=true` in `Directory.Build.props`, then run `cd windows; dotnet restore; dotnet build -c Release; dotnet test`. Expected: 0 warnings, 1 test passed, a `packages.lock.json` in each project.
- [ ] **Step 5:** Commit `build(windows): add the .net solution, pinned packages and windows ci`. Include the lockfiles.

### Task 2: Model and YAML (`rules.yaml`, `settings.yaml`)

**Files:**
- Create: `windows/src/TidyUpMyFiles.Core/Model/FileKind.cs`, `Condition.cs`, `Rule.cs`, `RulesYaml.cs`, `SizeParser.cs`
- Create: `windows/src/TidyUpMyFiles.Core/Storage/AppSettings.cs` (models and YAML only; loading comes in Task 10)
- Create: `shared/fixtures/rules/*.yaml` (the `docs/RULES.md` example, one file per condition and action, a Mac file with `/Users/x/...` paths and a `shortcut` step) and `shared/fixtures/rules/expected-errors.txt`
- Modify: `macos/Sources/TidyUpMyFilesCore/Model/FileKind.swift` (Windows installer extensions; see the decisions table)
- Test: `windows/tests/TidyUpMyFiles.Core.Tests/RulesYamlTests.cs`, `macos/Tests/TidyUpMyFilesCoreTests/SharedFixtureTests.swift`

**Interfaces:**
- Produces: `abstract record Condition` with one sealed record per Swift case (`All(IReadOnlyList<Condition>)`, `Any`, `Not(Condition)`, `Name(TextMatch)`, `FileExtension(IReadOnlyList<string>)`, `Kind(FileKind)`, `Size(NumberMatch)`, `Created/Modified/Added/Taken/LastOpened(DateMatch)`, `AgeDays(NumberMatch)`, `Tag(TagMatch)`, `Color(ColorLabel)`, `SourceUrl(TextMatch)`, `IsFolder(bool)`, `IsEmpty(bool)`, `Duplicate(bool)`, `Contents(TextMatch)`); `abstract record RuleAction` with `Move/Copy(string Destination, bool CreateFolders, ConflictPolicy OnConflict)`, `Rename(string Pattern, ConflictPolicy)`, `AddTags`, `RemoveTags`, `SetColor(ColorLabel)`, `Trash`, `Open`, `Shell(string Script)`, `Archive(string Destination, ConflictPolicy)`, `Extract(...)`, `MakeAlias(string Destination)`, `RunShortcut(string Name)`, plus `string Verb` (same strings as Swift); `record Rule`, `record WatchedFolder` (with `bool IsExcluded(string path)`), `record RulesConfig`; `static class RulesYaml { RulesConfig Decode(string yaml); string Encode(RulesConfig config); }`; `record AppSettings`, `record AISettings`, `record SmartTrashSettings`, `enum AIProviderKind { Ollama, OpenAI, Anthropic, Gemini }`, `static class SettingsYaml { Decode, Encode }`.
- YAML keys, defaults and error text match `Coding.swift` and `AppSettings.swift` exactly.

- [ ] **Step 1:** Write the failing tests. Port every `RuleEngineTests.swift`/`TemplateTests.swift` test that only decodes or encodes, then add:
  - `EveryFixture_DecodesAndRoundTrips`: for each `shared/fixtures/rules/*.yaml`, `Decode(Encode(Decode(text))) == Decode(text)`.
  - `MacFile_LoadsWithShortcutStepAndUnixPaths`: the Mac fixture decodes. Its `RunShortcut` step and its `/Users/x/Desktop` folder survive the round trip (Review Focus 5).
  - `SizeParser_ReadsUnits`: `"10 MB"` → `10_000_000`, `"1.5 GB"` → `1_500_000_000`, `"512"` → `512`. Check the Swift `SizeParser` first; if it uses 1024, use 1024 here too.
- [ ] **Step 2:** Run `dotnet test --filter RulesYaml`. Expected: FAIL (types missing).
- [ ] **Step 3:** Implement the types. YamlDotNet is used only as a node reader and writer (`YamlStream`, `YamlMappingNode`). Decoding is hand-written per key, the same way as the Swift `DynamicKey` coders, so unknown keys and error messages behave the same.
- [ ] **Step 4:** Run the tests. Expected: PASS.
- [ ] **Step 5:** Add `SharedFixtureTests.swift`, which decodes and round-trips the same fixtures in Swift. It runs in `ci-macos`.
- [ ] **Step 6:** Commit `feat(windows): read and write rules and settings yaml`.

### Task 3: Paths and the safety guard

**Files:**
- Create: `windows/src/TidyUpMyFiles.Core/Engine/PathTools.cs`, `Engine/SafetyGuard.cs`
- Test: `windows/tests/TidyUpMyFiles.Core.Tests/PathToolsTests.cs`, `SafetyGuardTests.cs`

**Interfaces:**
- Produces: `static class PathTools { string HomeDirectory; bool IsDemoHome; string ExpandTilde(string); string ResolveFolder(string rendered, string relativeToFolder); string SanitizeFileName(string); string Numbered(string fileName, int counter); bool IsInside(string path, string folder); string Canonical(string path); bool SamePath(string a, string b); }` and `sealed class SafetyGuard { void Check(string path); /* throws SafetyRefusal */ void CheckMove(string source, string destinationFolder); }`.
- `HomeDirectory` reads `TIDYUP_DEMO_HOME` exactly as in Swift.

- [ ] **Step 1:** Write the failing tests. Port the path and guard tests in `SelfMoveTests.swift` and `ExecutorTests.swift`, then add:
  - `ExpandTilde_UsesUserProfile` (with `TIDYUP_DEMO_HOME` set to the sandbox, `~/Downloads` → `<sandbox>\Downloads`).
  - `ResolveFolder_AcceptsDriveUncAndForwardSlashes`: `C:/x`, `D:\x` and `\\srv\share\x` stay absolute, and `Invoices/2026` lands inside the watched folder.
  - `Sanitize_ReplacesWindowsCharsAndReservedNames`: `a<b>c:d?.txt` → `a-b-c-d-.txt`, `CON.txt` → `_CON.txt`, `name. ` → `name`, `""` → `untitled` (Review Focus 4).
  - `Guard_RefusesWindowsSystemPlaces`: `%WINDIR%\x`, `%ProgramFiles%\x`, `%ProgramData%\x`, `%USERPROFILE%\AppData\Roaming\x`, `C:\` and `<sandbox>\repo\.git\config` all throw. A folder holding `app.exe` + `core.dll` throws.
  - `Guard_ComparesCaseInsensitively`: `c:\WINDOWS\temp` throws.
  - `Guard_RefusesMoveIntoItself`: moving `<sandbox>\A` into `<sandbox>\a\b` throws.
- [ ] **Step 2:** Run. Expected: FAIL.
- [ ] **Step 3:** Implement. `Canonical` = `Path.GetFullPath`, then resolve links with `FileSystemInfo.ResolveLinkTarget(returnFinalTarget: true)` on the deepest existing parent (port of `realPath`), then compare with `StringComparison.OrdinalIgnoreCase`.
- [ ] **Step 4:** Run. Expected: PASS.
- [ ] **Step 5:** Commit `feat(windows): add path tools and the safety guard`.

### Task 4: File facts and content facts

**Files:**
- Create: `windows/src/TidyUpMyFiles.Core/Engine/FileFacts.cs`, `Engine/ContentFacts.cs`
- Create: `windows/src/TidyUpMyFiles.Core/Platform/PropertyStore.cs` (COM `SHGetPropertyStoreFromParsingName`: read `System.Photo.DateTaken`, read and write `System.Keywords`), `Platform/AlternateStreams.cs` (read and write `path:TidyUpMyFiles.Tags`, `path:TidyUpMyFiles.Color`, read `path:Zone.Identifier`), `Platform/FileTags.cs`
- Test: `windows/tests/TidyUpMyFiles.Core.Tests/FileFactsTests.cs`, `ContentFactsTests.cs`, `FileTagsTests.cs`

**Interfaces:**
- Produces: `sealed record FileFacts` (same fields as Swift: `Path`, `IsDirectory`, `Size`, `Created`, `Modified`, `Added`, `Tags`, `ColorLabel`, `SourceUrls`, `Taken`, `LastOpened`, `IsEmpty`, `TextContent`, `DuplicateOf`, plus `FileName`, `BaseName`, `Extension`, `Kind`, `AgeReferenceDate`); `[Flags] enum FactNeeds` with `static FactNeeds ForRules(IEnumerable<Rule>)`; `static class FileFactsReader { FileFacts Read(string path, FactNeeds needs = FactNeeds.All); }`; `static class ContentReader { string? Text(string path); }`; `sealed class DuplicateIndex { DuplicateIndex(IEnumerable<string> items); string? OriginalFor(string path); }`; `static class FileTags { IReadOnlyList<string> Read(string path); void Write(string path, IReadOnlyList<string> tags); ColorLabel ReadColor(string path); void WriteColor(string path, ColorLabel label); }`.

- [ ] **Step 1:** Write the failing tests. Port the facts, contents and duplicate tests from `NewFeatureTests.swift` and `RuleEngineTests.swift`, then add:
  - `SourceUrl_ReadsZoneIdentifier`: write `[ZoneTransfer]\r\nZoneId=3\r\nReferrerUrl=https://a.example/\r\nHostUrl=https://a.example/f.pdf` into `f.pdf:Zone.Identifier`. Then `SourceUrls == ["https://a.example/f.pdf", "https://a.example/"]` (in the same order as Swift's `whereFroms`).
  - `Tags_RoundTripOnTxtThroughStream` and `Tags_RoundTripOnJpgThroughKeywords`: the second one also asserts that `PropertyStore` reads back `System.Keywords`.
  - `Color_RoundTripsThroughStream`.
  - `Contents_ReadsDocxPdfRtfTxt`, using small files written by the test. The `.docx` is a zip with `word/document.xml`. The PDF is a minimal one-page PDF with "invoice 42" written as a hex byte array in the test.
  - `Added_FallsBackToCreationTime`.
- [ ] **Step 2:** Run. Expected: FAIL.
- [ ] **Step 3:** Implement. Read only what `FactNeeds` asks for, as in Swift. A failed property-store read gives `null`, never an exception.
- [ ] **Step 4:** Run. Expected: PASS.
- [ ] **Step 5:** Commit `feat(windows): read file facts, tags, colours and download sources`.

### Task 5: Rule engine and name tokens (with shared golden fixtures)

**Files:**
- Create: `windows/src/TidyUpMyFiles.Core/Engine/RuleEngine.cs`, `Engine/TokenRenderer.cs`, `Engine/DatePattern.cs`
- Create: `shared/fixtures/engine/*.json`. Each case is `{ "now": ISO8601, "timeZone": "UTC", "facts": {…}, "rulesYaml": "…", "expected": [{"rule": "...", "steps": [{"verb":"move","target":"~/Pictures/Screenshots/2026-11"}]}] }`. At least one case per condition, per token and per `continue_matching` path.
- Test: `windows/tests/TidyUpMyFiles.Core.Tests/RuleEngineTests.cs`, `TokenRendererTests.cs`, `GoldenFixtureTests.cs`. Modify `macos/Tests/TidyUpMyFilesCoreTests/SharedFixtureTests.swift` to run the same engine fixtures.

**Interfaces:**
- Consumes: Task 2 models, Task 4 `FileFacts`.
- Produces: `sealed record PlannedStep(RuleAction Action, string Source, string? Target) { string Summary; }`, `sealed record RuleMatch(Rule Rule, IReadOnlyList<PlannedStep> Steps)`, `sealed class RuleEngine(DateTimeOffset now, TimeZoneInfo timeZone) { bool Evaluate(Condition, FileFacts); IReadOnlyList<Rule> MatchingRules(...); IReadOnlyList<RuleMatch> Matches(...); PlannedStep Step(RuleAction, FileFacts, int counter = 1); IReadOnlyList<PlannedStep> Plan(Rule, FileFacts); static string Abbreviate(string path); static string ArchiveBaseName(string fileName); }`, `sealed class TokenRenderer { static bool UsesCounter(string); string Render(string template, FileFacts facts, int counter = 1); }`, `static class DatePattern { string ToDotNet(string unicodePattern); }`.
- Fixture paths use `~` and `/`. Each test turns them into native paths before comparing.

- [ ] **Step 1:** Write the failing tests. Port all of `RuleEngineTests.swift`, then add `GoldenFixtureTests.EveryEngineFixturePasses` (one `[Theory]` row per JSON file) and `DatePattern_Translates` (`yyyy-MM-dd` unchanged, `EEEE d MMMM` → `dddd d MMMM`, `h:mm a` → `h:mm tt`, `'week' w` keeps the quoted text).
- [ ] **Step 2:** Run. Expected: FAIL.
- [ ] **Step 3:** Implement by porting `RuleEngine.swift` and `TokenRenderer.swift`. Format dates with `CultureInfo.InvariantCulture` for numbers and `CultureInfo.CurrentCulture` for `monthname`, the same as Swift's `Locale.current`.
- [ ] **Step 4:** Run. Expected: PASS. Ask before pushing, then let `ci-macos` confirm that Swift passes the same fixtures.
- [ ] **Step 5:** Commit `feat(windows): match rules and render name tokens like the mac engine`.

## Phase B: Doing things safely

### Task 6: Activity store and log files

**Files:**
- Create: `windows/src/TidyUpMyFiles.Core/Execution/ActivityStore.cs`, `Execution/ActivityLog.cs`
- Test: `windows/tests/TidyUpMyFiles.Core.Tests/ActivityLogTests.cs`, `ProgressTests.cs` (store parts)

**Interfaces:**
- Produces: `enum ActivityStatus { Done, Skipped, Failed, Undone }`, `sealed record UndoInfo` (`Kind { MoveBack, TrashCopy, RestoreTags, RestoreColor, … }` as in Swift), `sealed record ActivityRecord`, `sealed record ActivityQuery`, `sealed record RunSummary`, `sealed class ActivityStore : IDisposable { ActivityStore(string filePath, ActivityLogFile? logFile = null); long BeginBatch(string trigger, string folder); ActivityRecord Insert(ActivityRecord); void Update(ActivityRecord); IReadOnlyList<ActivityRecord> Query(ActivityQuery); IReadOnlyList<RunSummary> Runs(int limit); … }` with every public member of `ActivityStore.swift`; `sealed class ActivityLogFile { string FilePathFor(DateTime); static string Line(ActivityRecord, string? trigger, string time); void Write(ActivityRecord, string? trigger); static string Csv(IEnumerable<ActivityRecord>); }`.
- The SQL schema is copied from `ActivityStore.swift`, so both stores have the same tables.

- [ ] **Step 1:** Port `ActivityLogTests.swift` and the store tests in `ProgressTests.swift`. Expected: FAIL.
- [ ] **Step 2:** Implement with `Microsoft.Data.Sqlite`, using parameterized commands only. Open the database in WAL mode (`PRAGMA journal_mode=WAL`) so the app and `tidyup.exe` can share it.
- [ ] **Step 3:** Run. Expected: PASS.
- [ ] **Step 4:** Commit `feat(windows): record activity in sqlite and monthly log files`.

### Task 7: Recycle Bin and the core actions (move, copy, rename, trash, conflicts)

**Files:**
- Create: `windows/src/TidyUpMyFiles.Core/Platform/RecycleBin.cs` (`IFileOperation` COM interop), `Execution/TrashProviders.cs` (`ITrashProvider`, `SystemTrash`, `FolderTrash`), `Execution/ActionExecutor.cs` (move, copy, rename, trash and conflict handling)
- Modify: `windows/tests/TidyUpMyFiles.Core.Tests/SandboxTest.cs` (`SandboxTrash`, `NoOpener`, `Executor(bool shell = false)`)
- Test: `windows/tests/TidyUpMyFiles.Core.Tests/ExecutorTests.cs`, `SelfMoveTests.cs`, `RecycleBinTests.cs`

**Interfaces:**
- Consumes: Tasks 3, 4, 5 and 6.
- Produces: `interface ITrashProvider { string Trash(string path); }` (returns where the item went), `interface IFileOpener { void Open(string path); }`, `sealed record ExecutionOutcome { IReadOnlyList<ActivityRecord> Records; string? FinalPath; IReadOnlyList<string> ProducedPaths; }`, `sealed class ActionExecutor { ActionExecutor(ActivityStore store, SafetyGuard guardrail, ITrashProvider trash, IFileOpener opener, bool allowShellScripts); ExecutionOutcome Execute(IReadOnlyList<PlannedStep> steps, FileFacts facts, Rule rule, long batchId); }` (same signature shape as Swift's `execute`).

- [ ] **Step 1:** Port every test in `ExecutorTests.swift` and `SelfMoveTests.swift` that covers these actions, then add:
  - `Trash_FailsWithoutRecycleBin_FileStays`: a `SandboxTrash` set to throw `NoRecycleBinException` → the record is `Failed`, its message contains "no Recycle Bin", and the file still exists (Review Focus 1).
  - `Move_LockedFile_IsLoggedFailed`: hold a `FileStream(..., FileShare.None)` while moving → `Failed`, message contains "in use", no exception escapes (Review Focus 2).
  - `Rename_CaseOnly_Renames`: `report.PDF` + rename `{name}.pdf` → `report.pdf` exists, no `report 2.pdf` (Review Focus 3).
  - `Move_IntoLongPath_Works`: the destination folder path is more than 300 characters (Review Focus 4).
  - `RecycleBinTests.SystemTrash_ReturnsRecycledPath`. Mark it `[Trait("Category","RealRecycleBin")]` and skip it unless `TIDYUP_TEST_REAL_RECYCLE_BIN=1`. It recycles a temp file and asserts that the returned path is under `$Recycle.Bin`. Run it by hand once, never in CI.
- [ ] **Step 2:** Run. Expected: FAIL.
- [ ] **Step 3:** Implement `RecycleBin.Recycle(string path) : string` with `IFileOperation` (`FOF_NO_UI | FOFX_RECYCLEONDELETE | FOFX_EARLYFAILURE`) and an `IFileOperationProgressSink` that captures `psiNewlyCreated` in `PostDeleteItem`. If no new item comes back, the drive has no Recycle Bin: throw `NoRecycleBinException` and leave the file alone. A case-only rename moves through a temporary name.
- [ ] **Step 4:** Run. Expected: PASS.
- [ ] **Step 5:** Commit `feat(windows): move, copy, rename and recycle files safely`.

### Task 8: The other actions (tags, colour, archive, extract, alias, open, shell, shortcut)

**Files:**
- Modify: `windows/src/TidyUpMyFiles.Core/Execution/ActionExecutor.cs`
- Create: `windows/src/TidyUpMyFiles.Core/Platform/ShellLinks.cs` (`IShellLinkW`), `Platform/ShellOpener.cs` (`ShellExecuteEx`), `Platform/PowerShellRunner.cs`
- Test: `windows/tests/TidyUpMyFiles.Core.Tests/MoreActionsTests.cs`

**Interfaces:**
- Produces: `static class ShellLinks { void Create(string linkPath, string targetPath); string? Target(string linkPath); }`, `sealed class SystemOpener : IFileOpener`, `static class PowerShellRunner { (int ExitCode, string Output) Run(string script, string filePath, TimeSpan timeout); }`.

- [ ] **Step 1:** Port every test in `MoreActionsTests.swift` and the remaining action tests in `ExecutorTests.swift`, then add:
  - `Alias_CreatesLnkPointingAtFile`.
  - `Extract_RefusesEntriesOutsideDestination`: a zip with entry `..\evil.txt` → `Failed`, and nothing written outside the destination.
  - `Shell_Off_IsSkipped` and `Shell_On_SeesTidyupFileVariable`. The script `Set-Content -Path "$env:TIDYUP_FILE.seen" -Value ok` must create `<file>.seen`.
  - `Shortcut_IsSkippedOnWindows`: the status is `Skipped` with the message "Shortcuts are a Mac feature; this step is skipped on Windows".
- [ ] **Step 2:** Run. Expected: FAIL.
- [ ] **Step 3:** Implement. The undo data matches Swift for every action.
- [ ] **Step 4:** Run. Expected: PASS.
- [ ] **Step 5:** Commit `feat(windows): add tags, colours, zip, unzip, shortcuts, open and scripts`.

### Task 9: Undo, preview inspector, organizer

**Files:**
- Create: `windows/src/TidyUpMyFiles.Core/Execution/UndoService.cs`, `Execution/PreviewInspector.cs`, `Execution/Organizer.cs`
- Test: `windows/tests/TidyUpMyFiles.Core.Tests/UndoTests.cs`, `PreviewInspectorTests.cs`, `LiveModeTests.cs`, `ProgressTests.cs` (organizer parts)

**Interfaces:**
- Produces: `sealed class UndoService { void Undo(ActivityRecord); ActivityRecord UndoLast(); IReadOnlyList<(ActivityRecord, Exception)> UndoBatch(long batchId); }`; `PreviewConflict`, `StepPreview`, `PreviewDetail`, `static class PreviewInspector { IReadOnlyList<PreviewDetail> Inspect(IReadOnlyList<PreviewItem>); }`; `PreviewItem`, `ProcessResult`, `WorkProgress`, `sealed class Organizer { Organizer(RulesConfig, AppSettings, ActivityStore, ITrashProvider, IFileOpener); WatchedFolder? FolderForRoot(string); IReadOnlyList<string> Candidates(WatchedFolder); ProcessResult Process(IReadOnlyList<string>, WatchedFolder, string trigger, bool treatPreviewAsLive = false); IReadOnlyList<PreviewItem> Simulate(WatchedFolder, Rule? onlyRule = null, bool reportProgress = true); ProcessResult RunNow(WatchedFolder, string trigger = "run now"); ProcessResult Approve(IReadOnlyList<PreviewItem>); ProcessResult Approve(IReadOnlyList<AISuggestionItem>); void Cancel(); event Action<WorkProgress>? Progress; }`. `Approve(AISuggestionItem)` is added in Task 13.
- Undoing a Recycle Bin step moves the `$R…` file back to its original path. If the `$R…` file is gone (the bin was emptied), the step fails with "already removed from the Recycle Bin".

- [ ] **Step 1:** Port the undo, preview, live-mode and progress tests (`LiveModeTests.swift`, `ProgressTests.swift`, the undo parts of `ExecutorTests.swift`), then add `UndoBatch_RestoresEveryStepInReverse` and `Simulate_ChangesNothing` (a snapshot of the sandbox file list is equal before and after).
- [ ] **Step 2:** Run. Expected: FAIL.
- [ ] **Step 3:** Implement by porting the Swift files. Thread safety: guard `Organizer` state with a `lock` object. Progress reports are throttled as in Swift.
- [ ] **Step 4:** Run. Expected: PASS.
- [ ] **Step 5:** Commit `feat(windows): add undo, preview checks and the organizer`.

## Phase C: Services

### Task 10: Storage locations, rules store, settings, templates

**Files:**
- Create: `windows/src/TidyUpMyFiles.Core/Storage/AppPaths.cs`, `Storage/RulesStore.cs`, `Storage/SettingsStore.cs`, `Storage/Templates.cs`
- Modify: `macos/Sources/TidyUpMyFilesCore/Storage/Templates.swift` (Windows extensions and screenshot name in the shared templates; see the decisions table)
- Test: `windows/tests/TidyUpMyFiles.Core.Tests/TemplateTests.cs`, `StorageTests.cs`

**Interfaces:**
- Produces: `static class AppPaths { string SupportDirectory; string RulesFile; string SettingsFile; string DatabaseFile; string LogsDirectory; ITrashProvider DefaultTrash(); }` (`TIDYUP_HOME` and `TIDYUP_DEMO_HOME` as in Swift; in demo mode the Trash is `FolderTrash(<demo>\.Trash)`), `sealed class RulesStore { RulesConfig Load(); void Save(RulesConfig); }` (atomic write: temp file + `File.Replace`), `static class Templates { IReadOnlyList<Template> All; }` with the same IDs as Swift.

- [ ] **Step 1:** Port `TemplateTests.swift`, then add `AppPaths_UseAppDataAndDemoHome` and `RulesStore_SaveIsAtomic` (a reader running alongside the save never sees a half-written file).
- [ ] **Step 2:** Run. Expected: FAIL. **Step 3:** Implement. **Step 4:** Run. Expected: PASS.
- [ ] **Step 5:** Commit `feat(windows): store rules and settings in appdata and add ready-made rules`.

### Task 11: Folder watcher and watch service

**Files:**
- Create: `windows/src/TidyUpMyFiles.Core/Watch/FolderWatcher.cs`, `Watch/WatchService.cs`, `Watch/PartialFiles.cs`
- Test: `windows/tests/TidyUpMyFiles.Core.Tests/WatcherTests.cs`

**Interfaces:**
- Produces: `static class PartialFiles { bool IsPartial(string); bool HasPartialSibling(string); bool ShouldIgnore(string); }`, `sealed class FolderWatcher : IDisposable { FolderWatcher(IReadOnlyList<WatchRoot> roots, TimeSpan latency, TimeSpan stable, Action<IReadOnlyDictionary<string, IReadOnlyList<string>>> onReady); void Start(); void Stop(); void Ignore(IEnumerable<string> paths, TimeSpan? forHowLong = null); }`, `sealed class WatchService { bool IsRunning; void Restart(); void Stop(); void Ignore(IEnumerable<string>); IReadOnlyList<ProcessResult> RescanAll(); }`. The periodic rescan uses `settings.RescanMinutes` with a `System.Threading.Timer`.

- [ ] **Step 1:** Port `WatcherTests.swift`, then add `BufferOverflow_TriggersRescan` (raise the watcher's `Error` event by hand → the root is rescanned) and `EdgePartialDownload_IsIgnored` (`x.pdf.partial`).
- [ ] **Step 2:** Run. Expected: FAIL. **Step 3:** Implement. **Step 4:** Run. Expected: PASS.
- [ ] **Step 5:** Commit `feat(windows): watch folders and wait for files to finish`.

### Task 12: Smart Trash on the Recycle Bin

**Files:**
- Create: `windows/src/TidyUpMyFiles.Core/Trash/SmartTrash.cs`, `Platform/RecycleBinListing.cs`
- Test: `windows/tests/TidyUpMyFiles.Core.Tests/SmartTrashTests.cs`

**Interfaces:**
- Produces: `sealed record TrashItem(string Path, string? OriginalPath, DateTimeOffset TrashedAt, long Size)`, `sealed record SmartTrashPlan`, `interface ITrashListing { IReadOnlyList<TrashItem> Scan(); void Remove(TrashItem item); }` with `RecycleBinListing` (shell `IShellFolder2` on `CSIDL_BITBUCKET`; `PKEY_DateDeleted`, `PKEY_DisplacedFrom`) and `FolderTrashListing` (demo mode); `sealed class SmartTrash { SmartTrash(ITrashListing); IReadOnlyList<TrashItem> Scan(); static SmartTrashPlan Plan(IReadOnlyList<TrashItem>, SmartTrashSettings, DateTimeOffset now); (IReadOnlyList<TrashItem> Removed, IReadOnlyList<(TrashItem, Exception)> Failures) Empty(SmartTrashPlan); }`.

- [ ] **Step 1:** Port `SmartTrashTests.swift` against `FolderTrashListing`. Expected: FAIL.
- [ ] **Step 2:** Implement. Emptying the Recycle Bin is the only permanent removal, and it only happens after the person presses "Empty" in the app, the same as on Mac.
- [ ] **Step 3:** Run. Expected: PASS.
- [ ] **Step 4:** Commit `feat(windows): add smart trash for the recycle bin`.

### Task 13: AI suggestions and Credential Manager

**Files:**
- Create: `windows/src/TidyUpMyFiles.Core/AI/AIProvider.cs`, `AI/AISorter.cs`, `Platform/CredentialStore.cs`
- Modify: `windows/src/TidyUpMyFiles.Core/Execution/Organizer.cs` (`Approve(IReadOnlyList<AISuggestionItem>)`)
- Test: `windows/tests/TidyUpMyFiles.Core.Tests/AITests.cs`, `CredentialStoreTests.cs`

**Interfaces:**
- Produces: `interface IHttpTransport { Task<(int Status, byte[] Body)> SendAsync(HttpRequestMessage, CancellationToken); }`, `interface IAIProvider { Task<string> CompleteAsync(string system, string user, CancellationToken); }`, `sealed class HttpAIProvider(AIProviderKind kind, string endpoint, string model, string? apiKey, IHttpTransport transport)` (request bodies, headers and paths copied from `AIProvider.swift`, including `anthropic-version: 2023-06-01`), `static class CredentialStore { string? Read(AIProviderKind); bool Save(AIProviderKind, string key); void Delete(AIProviderKind); }`, `AIFileInput`, `AISuggestion`, `AISuggestionItem`, `sealed class AISorter` (prompt text copied from `AISorter.swift`, with "~/Library, system folders or app bundles" changed to "AppData, Windows or Program Files folders, or app folders").

- [ ] **Step 1:** Port `AITests.swift` with a fake transport, then add `CredentialStore_RoundTrip`. It uses a test-only target prefix `TidyUpMyFiles AI test/<guid>` and deletes the entry at the end.
- [ ] **Step 2:** Run. Expected: FAIL. **Step 3:** Implement. **Step 4:** Run. Expected: PASS.
- [ ] **Step 5:** Commit `feat(windows): add ai suggestions with keys in credential manager`.

### Task 14: `tidyup.exe`

**Files:**
- Create: `windows/src/TidyUpMyFiles.Cli/Program.cs`, `Cli/Commands.cs`
- Test: `windows/tests/TidyUpMyFiles.Core.Tests/CliTests.cs` (runs `Commands.Run(string[] args, TextWriter output)` in a demo home)

**Interfaces:**
- Produces: `static class Commands { int Run(string[] args, TextWriter output, TextWriter error); }`. The commands, flags, output text and exit codes are the same as `macos/Sources/TidyUpMyFilesCLI/main.swift`: `templates [add]`, `validate`, `sim [folder]`, `run [folder] [--include-preview]`, `undo [--batch N]`, `log [--search s] [--limit N]`, `mcp`, `--rules FILE`.
- `validate` also lists Mac-only parts: folders whose path starts with `/Users/`, `shortcut` steps, and shell scripts that start with `#!/bin/`.

- [ ] **Step 1:** Write tests: `Validate_FlagsMacOnlyParts` (on the Mac fixture from Task 2), `Sim_ChangesNothing`, `Run_Then_Undo_RestoresFile`, `UnknownCommand_ExitCode2`. Expected: FAIL.
- [ ] **Step 2:** Implement by porting `main.swift`.
- [ ] **Step 3:** Run. Expected: PASS. Then by hand: `$env:TIDYUP_DEMO_HOME="$env:TEMP\tidyup-demo"; dotnet run --project src/TidyUpMyFiles.Cli -- templates`. Expected: the template list.
- [ ] **Step 4:** Commit `feat(windows): add the tidyup command`.

### Task 15: MCP server

**Files:**
- Create: `windows/src/TidyUpMyFiles.Core/Mcp/McpServer.cs`
- Modify: `windows/src/TidyUpMyFiles.Cli/Commands.cs` (`mcp` reads stdin and writes stdout line by line)
- Test: `windows/tests/TidyUpMyFiles.Core.Tests/McpServerTests.cs`

**Interfaces:**
- Produces: `sealed class McpServer { McpServer(Func<Organizer> organizerFactory, RulesStore rules); string? Handle(string jsonLine); }`. Hand-written JSON-RPC with `System.Text.Json`, like `MCPServer.swift`: the same protocol-version negotiation, the same 8 tools with the same names, input schemas, `destructiveHint` and `readOnlyHint` annotations, and the same reply text. The off-limits message names the Windows places.

- [ ] **Step 1:** Port `MCPServerTests.swift`. Expected: FAIL. **Step 2:** Implement. **Step 3:** Run. Expected: PASS.
- [ ] **Step 4:** By hand: `claude mcp add tidyup-win-dev -e TIDYUP_DEMO_HOME=$env:TEMP\tidyup-demo -- <path>\tidyup.exe mcp`, then ask Claude to list the rules. Expected: the demo rules come back.
- [ ] **Step 5:** Commit `feat(windows): serve ai agents over mcp`.

## Phase D: The app

All UI tasks follow the same pattern. `AppModel` holds the state (a port of `AppModel.swift` that implements `INotifyPropertyChanged`), and the views bind to it. Each task's test covers its `AppModel` part. The look is checked with the screenshot hook from Task 16.

### Task 16: App shell, tray icon, theme, screenshot hook

**Files:**
- Create: `windows/src/TidyUpMyFiles.App/App.xaml(.cs)` (single instance through a named `Mutex`; a second launch brings the first one's window forward with a named pipe), `TrayIcon.cs` (the menu from `MenuContent.swift`), `MainWindow.xaml(.cs)` (a left navigation with the 7 sections, from `SettingsView.swift`), `AppModel.cs`, `Theme.xaml` (status colours from `Theme.swift`), `Assets/TidyUpMyFiles.ico` (drawn fresh from `IconArt.swift`'s shapes), `ScreenshotMode.cs` (`--screenshot file.png`, `TIDYUP_START_SECTION`, `TIDYUP_SHOT_DELAY`, `TIDYUP_APPEARANCE`, `TIDYUP_SHOT_SCENE`, rendered with `RenderTargetBitmap`)
- Test: `windows/tests/TidyUpMyFiles.App.Tests/AppModelTests.cs` (new project, `net10.0-windows`, added to the solution)

**Interfaces:**
- Produces: `sealed class AppModel : INotifyPropertyChanged` with the same state and commands as `AppModel.swift` (`Section`, `Config`, `Settings`, `Previews`, `Activity`, `Progress`, `Paused`, `RunNowCommand`, `UndoLastCommand`, …). Later tasks add to it. It reloads `rules.yaml` when the file changes outside the app (through `FileSystemWatcher` on the file).

- [ ] **Step 1:** Write `AppModel_ReloadsRulesWhenFileChanges` and `AppModel_PauseStopsWatcher`. Expected: FAIL.
- [ ] **Step 2:** Implement the shell and the model.
- [ ] **Step 3:** Run the tests. Expected: PASS. Then run `TidyUpMyFiles.exe --screenshot shot.png` with `TIDYUP_DEMO_HOME` set, once light and once dark. Look at both pictures.
- [ ] **Step 4:** Commit `feat(windows): add the tray app shell and main window`.

### Task 17: Overview, Rules tab and editors

**Files:**
- Create: `Views/OverviewView.xaml`, `Views/RulesView.xaml`, `Views/RuleEditor.xaml`, `Views/ConditionEditor.xaml`, `Views/ActionEditor.xaml` (+ code-behind and view models). Each one ports the Swift file of the same name.
- Test: `AppModelTests.cs` (rules part)

- [ ] **Step 1:** Write `AddTemplate_AddsInPreviewMode`, `EditRule_SavesToRulesYaml`, `ReorderRules_KeepsOrderInFile` and `ActionEditor_ShortcutShowsMacOnlyNote`. Expected: FAIL.
- [ ] **Step 2:** Implement. The colour picker shows "only TidyUpMyFiles sees this colour". The folder picker uses `Microsoft.Win32.OpenFolderDialog`.
- [ ] **Step 3:** Run the tests. Expected: PASS. Take screenshots with `TIDYUP_SHOT_SCENE=rule-editor` and `rules-folder`.
- [ ] **Step 4:** Commit `feat(windows): add the overview, rules list and rule editor`.

### Task 18: Preview, Activity and run report

**Files:**
- Create: `Views/PreviewView.xaml` (folding by folder, conflict badges, approve or skip), `Views/ActivityView.xaml` (search, filters, undo a step or a run, CSV export), `Views/RunReport.xaml`. Each ports the Swift file of the same name.
- Test: `AppModelTests.cs` (preview and activity parts)

- [ ] **Step 1:** Write `ApprovePreview_RunsAndRecords`, `PreviewFolding_SurvivesRescan` (the same bug the Mac fixed in `fix(preview): keep the folded state after a rescan`), `UndoRun_FromActivity` and `ExportCsv_WritesAllRows`. Expected: FAIL.
- [ ] **Step 2:** Implement. **Step 3:** Run. Expected: PASS. Take screenshots with `preview-folded` and `report`.
- [ ] **Step 4:** Commit `feat(windows): add preview, activity and run report`.

### Task 19: Smart Trash, AI and General tabs

**Files:**
- Create: `Views/SmartTrashView.xaml`, `Views/AIView.xaml`, `Views/GeneralView.xaml`, `Platform/LaunchAtLogin.cs` (HKCU Run key), `Notifications.cs` (balloon tips)
- Test: `AppModelTests.cs` (settings parts), `LaunchAtLoginTests.cs` (uses a test registry sub-key under `HKCU\Software\TidyUpMyFilesTests`, never the real Run key)

- [ ] **Step 1:** Write `AIKey_SavedOnlyInCredentialManager` (`settings.yaml` doesn't contain the key), `AllowScripts_DefaultsOff`, `LaunchAtLogin_WritesAndRemovesValue` and `ImportExportRules_RoundTrip`. Expected: FAIL.
- [ ] **Step 2:** Implement. **Step 3:** Run. Expected: PASS. Take screenshots with `ai-suggestions` and the general section.
- [ ] **Step 4:** Commit `feat(windows): add smart trash, ai and general settings`.

## Phase E: Ship

### Task 20: Packaging, release workflow, docs

**Files:**
- Create: `windows/scripts/publish.ps1` (`dotnet publish` the app and CLI, `-r win-x64` and `-r win-arm64`, `--self-contained`, `-p:PublishSingleFile=true`, `-p:Version=$env:VERSION`, then zip them as `TidyUpMyFiles-<version>-windows-<arch>.zip` with `SHA256SUMS.txt`)
- Modify: `.github/workflows/release.yml` (add a `windows-2025` job after the version job: `--locked-mode` restore, test, `publish.ps1`, `actions/attest-build-provenance` on the zips, upload to the same GitHub release)
- Modify: `README.md` (a Windows section: download, SmartScreen "More info → Run anyway", where files live, what differs from Mac), `docs/USER-GUIDE.md`, `docs/RULES.md` (Windows notes from the decisions table: tags, colours, `added`, `last_opened`, `shortcut`, PowerShell), `docs/CLI.md` (`tidyup.exe`, the `$env:` syntax), `docs/MCP.md` (Windows paths for Claude Code, Claude Desktop, Cursor and Codex), `docs/ARCHITECTURE.md` (the `windows/` tree, storage table, permissions), `CHANGELOG.md`, `AGENTS.md` and `CLAUDE.md` (Windows build and test commands, the Windows demo-home command), `.claude/skills/add-condition-or-action/SKILL.md` and `release-check/SKILL.md` (do it in both apps; check both)
- Modify: `THIRD_PARTY_NOTICES.md` (YamlDotNet, Microsoft.Data.Sqlite/SQLitePCLRaw, PdfPig licences)

- [ ] **Step 1:** Run `pwsh windows/scripts/publish.ps1` with `VERSION=0.0.0-local`. Expected: two zips and a checksum file. Each `TidyUpMyFiles.exe` starts in demo mode and shows the tray icon.
- [ ] **Step 2:** Run the `release-check` skill against both apps. Expected: no failures.
- [ ] **Step 3:** Commit `docs: document the windows app` and `ci(release): build and publish the windows zips`.

---

## Order and size

| Phase | Tasks | Result you can try |
| --- | --- | --- |
| A | 0–5 | Rules load, and `simulate` gives the same answers as on the Mac (tests) |
| B | 6–9 | Files really move, go to the Recycle Bin and come back with undo (tests) |
| C | 10–15 | `tidyup.exe` and the MCP server work in a demo folder |
| D | 16–19 | The tray app with every screen |
| E | 20 | Downloadable zips in the GitHub release |
