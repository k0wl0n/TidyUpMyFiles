# Batch ready-made rules and Make All Live — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** On a folder's page, tick several ready-made rules and add them in one click, and turn all of that folder's preview rules live in one click (after a question), in both apps.

**Architecture:** Two pure helpers per platform in the core (add many templates to a folder; make a folder's preview rules live), wrapped by `AppModel` methods that set the message, then UI on the folder page (tick boxes on cards, a selection bar pinned to the bottom, a Make All Live button) and, on Windows, a folder-row right-click item.

**Tech Stack:** .NET 10 WPF + xUnit (`windows/`); Swift/SwiftUI + XCTest (`macos/`, verified by the `ci-macos.yml` run since this PC has no Swift).

**Spec:** `docs/superpowers/specs/2026-12-09-batch-rules-design.md`

## Global Constraints

- New rules start in preview mode; nothing turns Live without the question "N rules will start moving files in PLACE. Make them live?" (singular: "1 rule will start moving files in PLACE. Make it live?").
- Make All Live changes only rules in that folder entry (by folder id) that are **enabled** and in **preview**; turned-off rules are untouched (stay off, stay preview). The count shown is the same set.
- One click = one config change (one rules.yaml save), never one save per rule.
- Exact copy: bar text "N selected"; buttons "Select All", "Deselect All", "Add N Rules" ("Add 1 Rule"; "Add Rules" when 0, disabled); "Make All Live (N in preview)"; added message "Added N rules to PLACE in preview mode. Use Make All Live when the preview looks right." ("1 rule"); none added: "PLACE already has these rules."; live message "Made N rules live in PLACE. Every step is logged and can be undone." ("1 rule").
- PLACE is the folder as shown (`PathTools.ForDisplay` / `PathTools.abbreviate`).
- Already-added cards show ticked, greyed, labelled "Added here", and cannot be toggled; Select All ticks only the rest.
- Ticks are kept by template id while the page is open (a rules reload must not clear them), cleared after Add, and forgotten when another folder is selected.
- The start page gallery (no folder selected) is unchanged: it keeps its "Add to" buttons. On the folder page the per-card "Add to …" button is removed; "More" stays and clicking it never toggles the tick.
- No new dependencies. `dotnet build -c Release` with no warnings; `dotnet test -c Release` green. Conventional Commits, lowercase.

## Review Focus

1. A rules.yaml change from outside while ticks are set (the page reloads) — ticks stay; a ticked rule that meanwhile got added shows "Added here" and is not counted.
2. Clicking Add when every ticked rule was already added elsewhere — message "PLACE already has these rules.", nothing saved twice.
3. A folder with disabled preview rules — not counted, not changed, button hidden if only those remain.
4. Declining the question — nothing changes, no message of success.
5. The same folder listed twice in rules.yaml — Make All Live touches only the selected entry (by id).

---

### Task 1: Core helpers (Windows and Mac)

**Files:**
- Modify: `windows/src/TidyUpMyFiles.Core/Storage/Templates.cs` (next to `Install`)
- Modify: `windows/src/TidyUpMyFiles.Core/Model/Rule.cs` (`WatchedFolder`)
- Modify: `macos/Sources/TidyUpMyFilesCore/Storage/Templates.swift`, `macos/Sources/TidyUpMyFilesCore/Model/Rule.swift`
- Test: `windows/tests/TidyUpMyFiles.Core.Tests/TemplateTests.cs`, `macos/Tests/TidyUpMyFilesCoreTests/TemplateTests.swift`

**Interfaces — Produces:**
- C#: `public static (RulesConfig Config, int Added) Templates.InstallMany(IEnumerable<Template> templates, RulesConfig config, string folderPath)` — calls `Install` for each, in the order given.
- C#: `WatchedFolder.PreviewRuleCount` (`int`, enabled && Mode == Preview) and `WatchedFolder WatchedFolder.WithPreviewRulesLive()`.
- Swift: `@discardableResult static func install(_ templates: [Template], into config: inout RulesConfig, folderPath: String) -> Int`; `WatchedFolder.previewRuleCount: Int`; `mutating func makePreviewRulesLive() -> Int`.

- [ ] **Step 1: Write the failing tests** (same cases both platforms)
  - `InstallMany_AddsEachOnceInCatalogOrder`: folder with `pdf` already in it; install `[images, pdf, screenshots]` into it → `Added == 2`; rules' template ids in catalog order; `pdf` appears once.
  - `InstallMany_NothingNew_ReturnsZeroAndSameConfig`: second identical call → `Added == 0`, config equal to before.
  - `WithPreviewRulesLive_ChangesOnlyEnabledPreviewRules`: folder with rules (enabled preview, disabled preview, enabled live) → `PreviewRuleCount == 1`; after: first is Live, second still disabled + Preview, third unchanged; new `PreviewRuleCount == 0`; `Id` kept.
- [ ] **Step 2:** `dotnet test -c Release --filter TemplateTests` in `windows/` → fails to compile.
- [ ] **Step 3:** Implement the C# and Swift members above.
- [ ] **Step 4:** `dotnet test -c Release --filter TemplateTests` → pass. (Swift checked in CI.)
- [ ] **Step 5:** Commit `feat(rules): add many ready-made rules and make a folder live in one step`.

### Task 2: Windows view models

**Files:**
- Modify: `windows/src/TidyUpMyFiles.App/AppModel.cs` (next to `Install`, `MakeRecommendedLive`)
- Modify: `windows/src/TidyUpMyFiles.App/ViewModels/TemplateModels.cs`, `FolderDetailModel.cs`, `RulesListModel.cs`
- Test: `windows/tests/TidyUpMyFiles.App.Tests/AppModelTests.cs`

**Interfaces:**
- Consumes: Task 1.
- Produces:
  - `AppModel.InstallMany(IReadOnlyList<Template> templates, string folderPath)` (sets `Config` once and `Message`), `AppModel.MakeFolderLive(Guid folderId)` (replaces that folder entry once; message), `static string AppModel.MakeAllLiveQuestion(int count, string place)`.
  - `SelectableTemplateModel : ObservableObject` in TemplateModels.cs: `Template`, `Title`, `Detail` (via `TemplateStyle.Detail(template, folderPath)`), `Glyph`, `BrushKey`, `AddedHere`, `bool IsSelected` (set ignored while `AddedHere`), `MenuSource MoreMenu`, `string AccessibleName` ("Images, selected" / "Images, not selected" / "Images, already added here").
  - `FolderDetailModel`: `Gallery` becomes `IReadOnlyList<SelectableTemplateModel>`; `SelectedCount`, `SelectionText`, `AddSelectedTitle`, `SelectAllCommand`, `DeselectAllCommand`, `AddSelectedCommand` (CanExecute when `SelectedCount > 0`), `HasPreviewRules`, `MakeAllLiveTitle`, `MakeAllLiveCommand`, `Func<string, bool>? ConfirmMakeAllLive`. Ticks live in a `HashSet<string>` of template ids so `Reload` can rebuild the cards and keep them.
  - `RulesListModel.ConfirmMakeAllLive` (`Func<string, bool>?`, passed to each `FolderDetailModel` it creates) and `FolderRowModel.MakeAllLiveCommand` (set by `RulesListModel`, asks the same question, enabled when that folder has preview rules).

- [ ] **Step 1: Write the failing tests**
  - `AddSelected_AddsTickedRulesInPreviewAndClearsTicks`: detail for Inbox; tick `images` and `pdf`; execute `AddSelectedCommand` → Inbox has both with `Mode == Preview`; `SelectedCount == 0`; message == "Added 2 rules to … in preview mode. Use Make All Live when the preview looks right.".
  - `SelectAll_SkipsRulesAlreadyHere`: Inbox already has `pdf`; `SelectAllCommand` → `SelectedCount == Templates.All.Count - 1`; pdf card `IsSelected == false`, setting it true stays false.
  - `Ticks_SurviveARulesReload`: tick `images`; change the config from outside (save rules.yaml, wait for reload as `AppModel_ReloadsRulesWhenFileChanges` does) → `images` still ticked.
  - `MakeAllLive_AsksFirst_DecliningChangesNothing`: Inbox with 2 enabled preview rules + 1 disabled; `ConfirmMakeAllLive` returns false and records the question → question == "2 rules will start moving files in …. Make them live?"; config unchanged.
  - `MakeAllLive_TouchesOnlyThisFolder`: second folder with a preview rule; confirm true → Inbox's 2 enabled rules Live, disabled one untouched, other folder's rule still Preview; `HasPreviewRules == false`.
- [ ] **Step 2:** `dotnet test -c Release --filter AppModelTests` → fails.
- [ ] **Step 3:** Implement the Interfaces above. `TemplateCardModel` stays for the start page.
- [ ] **Step 4:** Tests pass; `dotnet build -c Release` no warnings.
- [ ] **Step 5:** Commit `feat(windows): tick several ready-made rules and make a folder live at once`.

### Task 3: Windows folder page and sidebar menu

**Files:**
- Modify: `windows/src/TidyUpMyFiles.App/Views/RulesView.xaml` (FolderDetailModel template; FolderRowModel template), `RulesView.xaml.cs` (set `ConfirmMakeAllLive` with a `MessageBox` OK/Cancel, title "Make all live?", like `ConfirmRemoveFolder`), `Views/ViewResources.xaml` (new `DataTemplate` for `SelectableTemplateModel`)
- Test: `windows/tests/TidyUpMyFiles.App.Tests/ViewsSmokeTests.cs`

- [ ] **Step 1:** Add a smoke test `FolderPage_ShowsSelectionBarAndMakeAllLive` in the style of the existing ones: render the folder page for a folder with one preview rule; find buttons named "Select All", "Deselect All", "Add Rules" (disabled) and "Make All Live (1 in preview)".
- [ ] **Step 2:** Run it → fails.
- [ ] **Step 3:** Build the UI:
  - Folder page root: `DockPanel`; a bar `Border` docked Bottom **outside** the `ScrollViewer` (always in view): `SelectionText`, Select All, Deselect All, accent "Add N Rules".
  - "Make All Live (N in preview)" button after Simulate, visible only when `HasPreviewRules`.
  - Card: the card body is a `CheckBox` (custom template drawing the existing card look with a tick at the top right) so Tab/Space toggle it; `AddedHere` → disabled, shown ticked, "Added here" label; `AutomationProperties.Name="{Binding AccessibleName}"`. The "More" button sits above the CheckBox in the card's `Grid`, so clicking it does not toggle.
  - Intro caption under "Ready-made rules for …": "Tick the rules you want, then Add. Rules already here show “Added here”."
  - Folder row `ContextMenu`: "Make All Live" bound to `MakeAllLiveCommand`.
- [ ] **Step 4:** Tests pass; run the app in demo mode (`TIDYUP_DEMO_HOME`), take a screenshot of the folder page, check light and dark.
- [ ] **Step 5:** Commit `feat(windows): selection bar and make all live on the folder page`.

### Task 4: Mac app

**Files:**
- Modify: `macos/Sources/TidyUpMyFilesApp/AppModel.swift` (next to `install`, `makeRecommendedLive`), `macos/Sources/TidyUpMyFilesApp/RulesTab.swift` (`TemplateGrid`, `TemplateCard`, `FolderDetail`)
- Test: `macos/Tests/TidyUpMyFilesCoreTests/TemplateTests.swift` (already covered by Task 1; the App target has no tests)

**Interfaces — Produces:** `AppModel.install(_ templates: [Templates.Template], folderPath: String)`, `AppModel.makeFolderLive(_ folderID: UUID)`, `static func AppModel.makeAllLiveQuestion(count: Int, place: String) -> String`; `TemplateGrid(target: String?, selection: Binding<Set<String>>? = nil)`.

- [ ] **Step 1:** `TemplateGrid`/`TemplateCard`: with a `selection`, tapping the card toggles its id, a checkmark circle shows top right, the "Add to" button is gone, added ones are greyed with "Added here"; `.accessibilityAddTraits(.isButton)` and label as in Task 2's `AccessibleName`. "More" menu stays and does not toggle.
- [ ] **Step 2:** `FolderDetail`: `@State selection: Set<String>`, cleared in `.onChange(of: folder.id)` and after Add; the bar as `.safeAreaInset(edge: .bottom)` on the `ScrollView`; "Make All Live (N in preview)" next to Simulate with an `.alert` carrying the question ("Make Live" / "Cancel").
- [ ] **Step 3:** Push and confirm `ci-macos.yml` builds with no warnings and tests pass.
- [ ] **Step 4:** Commit `feat(macos): tick several ready-made rules and make a folder live at once`.

### Task 5: Docs

**Files:** `README.md`, `docs/USER-GUIDE.md`, `CHANGELOG.md` (Unreleased)

- [ ] **Step 1:** Describe ticking several ready-made rules on a folder's page and Make All Live (with its question, and that turned-off rules stay off) where the guide covers ready-made rules and preview/live; one CHANGELOG line each.
- [ ] **Step 2:** Commit `docs: describe adding several rules and make all live`.
