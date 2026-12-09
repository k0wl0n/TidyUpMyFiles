# Add many ready-made rules at once, and make a folder's rules live at once

## Why

A folder often needs several ready-made rules. Today each card has its own "Add to …" button, and each rule
is switched from Preview to Live on its own. With a dozen rules that is a dozen clicks, twice.

## What

On a folder's page (Rules screen, folder selected; also where "Watch a Folder…" lands):

```
Ready-made rules for D:\Scans
┌──────────────────────────────────────────────────────────┐
│ 4 selected   [Select all] [Deselect all]   [Add 4 Rules] │   pinned to the bottom of the page, always in view
└──────────────────────────────────────────────────────────┘
┌ [x] Images ───────────┐  ┌ [ ] PDF files ────────────┐
┌ [✓] Screenshots  Added┐   ← already in this folder: ticked, greyed out, cannot be picked
```

- Every ready-made card on the folder page gets a tick box; ticking anywhere on the card toggles it.
  The per-card "Add to …" button goes away on this page (the bar replaces it); "More" stays.
- **Select all** ticks every rule not yet in the folder; **Deselect all** clears the ticks.
- **Add N Rules** (disabled at 0) adds the ticked rules in gallery order, each in preview mode, as one
  change. Message: "Added 4 rules to D:\Scans in preview mode. Use Make All Live when the preview looks right."
  The ticks clear afterwards; ticks are also forgotten when you leave the folder.
- Above that, next to Run Now / Simulate: **Make All Live (5 in preview)**, shown only when the folder has rules
  in preview. It first asks: "5 rules will start moving files in D:\Scans. Make them live?" Yes switches every
  enabled preview rule in that folder to Live in one change; rules that are turned off are not counted and stay as they are.
- Windows also gets "Make All Live" in the folder row's right-click menu in the sidebar (same question).

Both apps (Windows and Mac) get the same behaviour and wording.

## Approaches

1. **Tick boxes on the folder page** — chosen. Works for new and existing folders, one place to learn.
2. A dialog right after adding a folder — denser list, but only at that moment.
3. Both — two places for one job.

## Not doing

- Copying rules from another folder (can come later).
- Tick boxes on the start page gallery (no folder selected); it keeps its "Add to" buttons.
- A global "make everything live" across all folders: Live moves real files, so it stays per folder, with a question.

## Constraints

- New rules still start in preview (the "preview first" rule); Live only after the question.
- Changes go through the normal rules save, so they reach rules.yaml once per click, not once per rule.
- Update README, docs/USER-GUIDE.md and CHANGELOG.md.

## Left to the builder

Exact layout, keyboard access (tick boxes reachable by Tab/Space, accessible names like "Images, not selected"),
and the tests (adding several templates keeps order and skips ones already there; Make All Live touches only
that folder's preview rules).
