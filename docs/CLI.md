# Command line (`tidyup`)

`tidyup` uses the same rules file, settings and history as the app. On macOS, build it with
`macos/scripts/build-app.sh` and copy `macos/build/tidyup` somewhere on your `PATH`. On Windows, it is
`tidyup.exe` in the download zip (next to `TidyUpMyFiles.exe`); add that folder to your `PATH`, or build it
with `dotnet publish windows/src/TidyUpMyFiles.Cli -c Release`.

```sh
tidyup templates                # list the ready-made rules
tidyup templates add            # add the missing ones (preview mode)
tidyup validate                 # check rules.yaml
tidyup sim [~/Downloads]        # what would happen; changes nothing
tidyup run [~/Downloads]        # act on live rules (add --include-preview for preview rules too)
tidyup undo [--batch 12]        # undo the last action or a whole run
tidyup log --search invoice     # activity log (--limit N)
tidyup mcp                      # serve AI agents over MCP (see MCP.md)
```

Every command accepts `--rules FILE` to use another rules file.

## Environment

| Variable | Effect |
| --- | --- |
| `TIDYUP_HOME=/some/folder` | keep rules, settings and history in another folder |
| `TIDYUP_DEMO_HOME=/some/folder` | demo mode: `~`, the Trash, settings and logs all live inside that folder |

In PowerShell, set them with `$env:` (they last for that window only):

```powershell
$env:TIDYUP_DEMO_HOME = "$env:TEMP\tidyup-demo"
tidyup.exe sim ~\Downloads
```

On Windows `~` is `%USERPROFILE%`, and both `/` and `\` work in paths; output shows full Windows paths with `\`. With
`TIDYUP_DEMO_HOME` set, only folders inside the demo folder are used. `tidyup validate` also lists the
Mac-only parts of a rules file (`/Users/...` folders and `shortcut` steps), which are skipped.
