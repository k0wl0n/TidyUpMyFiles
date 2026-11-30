# Shared fixtures

Rule and engine test cases that both the macOS and the Windows app run, so the two apps behave the same
way for the same rules and files.

## Engine cases (`engine/*.json`)

Each file is one file and one rules file, with the rules and steps they must produce. Both the macOS and the
Windows tests read every file here, so a change to matching or name tokens has to agree on both.

```json
{
  "note": "what this case shows (optional)",
  "now": "2026-01-01T00:00:00Z",
  "timeZone": "UTC",
  "facts": { "path": "~/Downloads/Report Final.pdf", "size": 5000, "created": "2025-12-22T00:00:00Z" },
  "rulesYaml": "version: 1\nfolders: ...",
  "expected": [ { "rule": "Name", "steps": [ { "verb": "move", "target": "~/Sorted/pdf/Report Final.pdf" } ] } ]
}
```

- `facts` keys: `path`, `isDirectory`, `size`, `created`, `modified`, `added`, `taken`, `lastOpened` (ISO 8601),
  `tags`, `colorLabel` (name), `sourceURLs`, `isEmpty`, `textContent`, `duplicateOf` (path). Only `path` is required.
- Paths use `~` for the home folder and `/` as the separator; each test turns them into its own native paths.
- `expected` lists the matching rules in order, each with its planned steps (`verb` is the YAML key, `target`
  is left out for steps without one). `now` and `timeZone` are fixed, and facts come from the file, never from disk.
- `windowsTarget` replaces `target` in the Windows tests where Windows names the result differently
  (an `alias` is a `.lnk` shortcut there).
