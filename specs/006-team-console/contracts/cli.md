# Contract: CLI changes

## `team console [--add <folder>]` (human only)

- Refused inside an agent session with the same check and message as `team up`
  (`RefuseInsideAgentSession`, exit 2, `validation_error`). Also refused when standard input or
  output is not a terminal (`validation_error`: "team console needs a terminal").
- `--add <folder>`: registers the project of `<folder>` (walks up to `.team/config.json`) in
  `projects.json` without opening the UI; prints `Added project <name> (<folder>).` Fails with
  `unauthorized` if there is no `human` token for it.
- Started inside a project folder: that project is registered (upsert) and opened in project view.
  Elsewhere: the all-projects overview.
- `--json`, `--as`, `--project`, `--server` are rejected (`validation_error`).
- Exit 0 on quit; on an unhandled error the terminal is restored first, then the error is printed
  as any CLI error.

## Changed commands

| Command | Change |
|---|---|
| `team init` | also upserts the project in `projects.json` |
| `team up`, `team restart` | also upsert the project in `projects.json` (before starting runners) |
| `team board --web` | creates a board token for every known project on the same server (origin) as the current one and puts them in the link's fragment (R7); output unchanged except one line `Switcher: N projects.` when N > 1 |
| `team logs` | output unchanged (formatter moved to `LogFollower`) |

## Palette rules (in the console, not a CLI command)

Accepted: every `team` command with its normal options and `--json`, run as `human` in the selected
project (R5). Rejected before running, with `"<x> is not available in the console"` plus a hint:

| Rejected | Hint |
|---|---|
| `--project`, `--server`, `--as` (also `--opt=value`) | "switch project with `p`; commands run as human" |
| `serve`, `run-agent`, `permit` | "run it in a terminal of its own" |
| `console` | "you are in it" |
| `attach` | "select the agent and press Enter" |
| empty line, unbalanced quotes | parse error text from System.CommandLine |
