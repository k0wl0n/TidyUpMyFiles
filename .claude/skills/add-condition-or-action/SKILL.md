---
name: add-condition-or-action
description: Add a new rule condition (what to look for) or action (what to do) to TidyUpMyFiles, end to end — model, YAML, engine, executor, undo, preview, editor UI, tests and docs, in both the macOS and Windows apps.
---

# Add a condition or an action

Work through every layer in **both apps** (`macos/` Swift, `windows/` C#); a half-added condition or
action breaks loading, preview or undo, and the two apps must agree. If one platform genuinely can't do it
(like Shortcuts on Windows), keep the rule loadable there, skip the step with a clear message and say so in
`docs/RULES.md`.

## A new condition

1. Model — macOS `macos/Sources/TidyUpMyFilesCore/Model/Condition.swift`; Windows
   `windows/src/TidyUpMyFiles.Core/Model/Condition.cs`. Add the case (and any match type).
2. YAML, both directions — macOS `Model/Coding.swift`; Windows `Model/ConditionYaml.cs` (and `RulesYaml.cs`).
3. The fact it needs — macOS `Engine/FileFacts.swift`; Windows `Engine/FileFacts.cs`. If reading it is slow
   (Spotlight, property store, file contents, hashing), add a `FactNeeds` flag and set it in
   `FactNeeds.forRules`, so it is only read when a rule uses it. Windows-only reads go in `Platform/`.
4. Evaluate it — `Engine/RuleEngine.swift` / `Engine/RuleEngine.cs`.
5. Editor — macOS `macos/Sources/TidyUpMyFilesApp/ConditionEditor.swift`; Windows
   `windows/src/TidyUpMyFiles.App/Views/ConditionEditor.xaml(.cs)`.

## A new action

1. Model — `Model/Rule.swift` / `Model/Rule.cs`: the `Action` case and its `verb`.
2. YAML — `Model/Coding.swift` / `Model/RulesYaml.cs`.
3. Plan — `Engine/RuleEngine`: `step(for:)`, the planned target and the summary text shown in Preview.
4. Do it — `Execution/ActionExecutor` (both apps). Call `guardrail.check` (`SafetyGuard`), respect
   `ConflictPolicy`, never delete (use the `TrashProvider`: the Trash on macOS, the Recycle Bin on
   Windows), and log a record **with `UndoInfo`**.
5. Undo — `Execution/UndoService`.
6. Preview — `Execution/PreviewInspector`: predicted clashes and new folders.
7. Editor row — macOS `ActionEditor.swift`; Windows `Views/ActionEditor.xaml(.cs)`.
8. Anything that runs other programs (like shell scripts and Shortcuts) must be off by default behind a
   setting in `AppSettings` (both apps).

## Both

- Tests (temporary folders and the fake Trash / Recycle Bin only): YAML round trip, matching or doing it,
  and undo putting everything back. Add a case to `shared/fixtures/` when the behaviour is the same on both
  systems, so both test suites prove it.
- Docs: the tables and the "On Windows" notes in `docs/RULES.md`, the Features list in `README.md`,
  `CHANGELOG.md`.
- Check both: in `macos/` run `swift build` (no warnings) and `swift test`; in `windows/` run
  `dotnet build -c Release` (warnings are errors) and `dotnet test -c Release`.
