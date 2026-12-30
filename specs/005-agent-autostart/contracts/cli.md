# Contract: new `team` commands (005)

Global options as in 001 (`--as`, `--project`, `--json`, `--server`). HOTFIX-005: inside an agent
session (`TEAM_AGENT` or `AGENT_TEAM_RUNNER` set) `--as` must be `TEAM_AGENT` (case-insensitive),
otherwise every command fails with validation_error `refused inside an agent session: you are
<TEAM_AGENT>.` (`AGENT_TEAM_RUNNER` without `TEAM_AGENT`: `refused inside an agent session:
AGENT_TEAM_RUNNER is set without TEAM_AGENT.`; `TEAM_AGENT` set to a reserved name, `human`, `all`
or `lead`: `refused inside an agent session: <name> is a reserved name, not an agent.`, with or
without `--as`; `TEAM_AGENT` set but blank: `refused inside an agent session: TEAM_AGENT is set but
blank.`; one helper decides "inside an agent session" for every check: either variable set to
anything non-empty, PR #15 review 6); without `--as` the command acts as `TEAM_AGENT`; and the human token is
never used there to resume an agent the CLI has no token for (unauthorized instead). `team join <name>` there
accepts only `TEAM_AGENT` too (same error). A parse error (unknown or repeated option, …) is always
a validation_error, never an unhandled exception. Also refused there (validation_error ``team <command>` is refused
inside an agent session (<VARIABLE> is set): …`): `serve`, `init`, `board --web` (open or revoke
links), `attach`, `runners`, and `logs` of another agent (its own log is allowed), besides `up`,
`run-agent`, `stop`, `restart` (FR-015). Wider permissions (up, restart, run-agent): an agent without `state.json` (first start)
is compared with the defaults (ask or narrower, no `allow`, no `acceptRisk`, workdir inside the
project or inside a git worktree of the project's repository, read from the `.git` files with the
repository's back-link checked, as `git worktree list` does; a `.git` folder that is no repository, such as an empty one, is passed over as git does; PR #15 review 5; `deny` only narrows): each thing beyond them is listed (`<name>: first start: permissions
<p>` / `acceptRisk true` / `workdir <w> (outside the project)` / `allow <rule>`) and needs the same
confirmation as a widening (`--accept-wider` without a terminal) (HOTFIX-005). Terminal output (every command,
stdout and stderr): control characters (C0, C1) except newline, tab and `\r\n`, Unicode format
characters (bidi, zero-width), line/paragraph separators and lone surrogates are written as
`\uxxxx` (the rules of the permit question); in `--json` output that is the same JSON string. `contract publish <name> <file>` there reads only a file inside the agent's working folder (its
runner's `workdir` from `agent.json`, otherwise the project root, the folder holding
`.team/config.json`; PR #15 review 3; T-16: with no project folder above the current folder, or one
of another project than the command's, validation_error `… needs your project folder: no project
folder (.team/config.json) above <folder>.` / `… <root> belongs to another project, not to <name>.`), both resolved with links followed, and reads the resolved
path: otherwise validation_error `Inside an agent session `team contract publish` reads only files
inside your working folder <folder>: <path> is not.` A file in the Agent Team data folder is always
refused there: `Inside an agent session `team contract publish` never reads files in the Agent Team
data folder <folder>: <path> is there.` Note (T-18): an interactive agent working in a separate git
worktree cannot publish contracts from there when the worktree has no `.team/config.json` (the file
is not committed, so a new worktree does not have it): `team` finds no project folder above the
current folder; publish from the project folder, or hand the file to an agent working there. None of these commands
calls a new REST endpoint: they use the existing ones (join, status, inbox/wait, ack, messages,
questions) and the files of [runner.md](runner.md).

| Command | Owner | Effect |
|---|---|---|
| `team up [name…]` | be-dev | validates `agents.json`; for each listed agent (default all) without a live runner: writes the confirmed agent to its runner folder's `spec.json` (owner-only) and starts `team run-agent <name> --spec-file <that file>` detached; installs the Copilot hook if a Copilot agent uses `ask`/`edits`; prints one line per agent (`started`, `already running`, `cannot start: <reason>`, also `cannot start: <cli> <version> is older than the minimum <min> (run `team doctor`)`; a version that cannot be read does not stop it); warns for `trusted`, and (T-48) for each selected agent, running or not, whose folder has an old `TEAM.md`, or none that can be read: `warning: <agent>: <file> has version <n>, the installed template has version <m>…`, `… has no version…`, `warning: <agent>: no <file>…` or `warning: <agent>: cannot read <file>: <reason>` (a named pipe or device is `not a regular file` and is never read); never stops the start. Refused inside an agent session (FR-015) |
| `team run-agent <name> [--spec-file <runner>/spec.json] [--accept-wider]` | be-dev | the runner in the foreground (debug, E2E, and what `up` starts). With `--spec-file` (what `up`/`restart` pass): runs that spec, not `agents.json` (an edit after the confirmation does not count); only the runner's own `spec.json`, for that agent, read once then deleted, re-validated by the adapter. Like `up`, it refuses a CLI older than the adapter's minimum (`validation_error`) and installs the Copilot hook for a Copilot agent that asks. Without it: reads `agents.json` and checks wider permissions itself under `runner.lock` like `up` (FR-015 rests on environment variables an agent can unset): no terminal → `validation_error` unless `--accept-wider` (PR #14) |
| `team stop [name…] [--all] [--now]` | be-dev | writes the stop request; waits up to 10 s for the runners to stop (turns in progress: says it will stop after the turn unless `--now`). `--all` = the agents of `agents.json` plus every runner folder of the project; an invalid `agents.json` (being edited, a deleted workdir) falls back to the runner folders, so live runners stay stoppable (PR #14) |
| `team restart <name> [--now]` | be-dev | stop, then start on the same session |
| `team runners [--json]` | be-dev | table: agent, state, cli, session (8 chars), last turn, turns/h, permission, error. `--json`: array of state.json objects plus derived `state` |
| `team logs <name> [-f] [--raw] [--turns n]` | fe-dev | readable lines (adapter `Describe`) of the last `n` turns (default 1); `-f` follows; `--raw` prints the JSONL |
| `team attach <name> [--now]` | fe-dev | FR-017; prints `waiting for the current turn…` when needed; exit code of the CLI |
| `team doctor [--json]` | fe-dev | per CLI: found / path / version / minimum / ok; per agent: can start or why not; exit 1 if an agent cannot start. Before the CLI checks, doctor warns if the selected server’s saved TLS certificate is unreadable, expired or expires within 30 days. This warning leaves the exit code unchanged and appears in `--json` as the optional top-level string `certificateWarning`. After the agents, the same `TEAM.md` warnings as `up` (`warning` of the agent in `--json`); they do not change the exit code. On Unix a line `process isolation: setsid|perl|missing`; `missing` → every agent `cannot start: process isolation missing: install setsid (util-linux) or perl`. A Windows batch launcher (`.cmd`/`.bat`) is never run: doctor reports `batch launcher <path> is not supported; install the native executable`, and `up` (`cannot start: …`), `run-agent` and `attach` (validation_error) refuse it |
| `team permission list [--all]`, `approve|deny|escalate|block <id> [--reason <text>]` | be-dev | 010: the agents' permission requests ([delegation.md](../../010-permission-delegation/contracts/delegation.md) §5-6); `list` shows each request whole, on its own line |
| `team permit --mcp` / `team permit --copilot-hook` / `team permit --claude-hook` (010) | fe-dev | [permit.md](permit.md); not meant for humans (hidden from the main help list is not required) |

Output format: same conventions as the other commands (`Printer`, `--json`, errors from
`errors.md`). Times shown in local time, stored UTC.
