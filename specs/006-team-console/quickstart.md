# Quickstart: validating the Team Console

Prerequisites: a local server (`docker compose up -d` or `team serve`), the `team` CLI built from
this branch on PATH, two projects initialised in two folders (`team init` in each, `A` and `B`),
each with an `agents.json` of one agent. The fake CLI (`tests/AgentTeam.FakeCli`) on PATH as
`claude` makes every step free and deterministic (its `FAKE_CLI_*` variables, e.g. `FAKE_CLI_SCRIPT`,
`FAKE_CLI_SLEEP_MS`, script what a turn does and how long it lasts).

| # | Scenario | Steps | Expected |
|---|---|---|---|
| Q1 | Overview (US1) | `team up` in A and B; `team console` outside both folders | both projects listed with their agents `waiting` within 2 s |
| Q2 | One-key answer (US1) | make A's agent request a permission (fake CLI); in the console select the question, press `y` | the agent's turn continues; question gone from the list; B unchanged; `team inbox --as human` in A shows the answer |
| Q3 | Stale question (US1 sc. 3) | a question pending; answer it with `team answer` in another terminal | gone from the console within 2 s; `y` on it shows "no longer pending" |
| Q4 | Refused in an agent session (FR-016) | `TEAM_AGENT=dev-1 team console` | exit 2, same message as `team up` |
| Q5 | Project and agent views (US2) | `p` → A; send A's agent a message from another terminal; `l` on the agent | the agent's activity (log and messages) and, with `f`, the feed update within 1–2 s |
| Q6 | Attach and back (US2 sc. 3–4) | `a` on A's agent; type in the CLI; exit it | the CLI had the terminal; runner `attached` then `waiting`; console back on the same agent with the exit code; on an agent with no session `a` shows `team attach`'s text |
| Q7 | Palette (US3) | `:` then `task add "Login form" --assign dev-1`; then `: up --as dev-1`; then `: serve` | task in todo for dev-1 and its turn starts; the other two rejected with the hint |
| Q8 | Add agent (US4) | `A`, profile `tester`, name `tester-2`, confirm permissions | `../A-tester-2` worktree on `agent/tester-2`; entry in `agents.json`; `tester-2 waiting`; its first turn got the starting prompt; repeating with the same name is refused before any change |
| Q9 | Platforms (SC-004) | Q1, Q2, Q6 on Linux, WSL, macOS Terminal, Windows Terminal; resize during Q6 | same results; CLI got the new size; console redrawn on return |
| Q10 | Offline project (FR-017) | stop the server of B only (two servers) | B `offline` with last state, A keeps updating, B reconnects by itself |
| Q11 | Hostile text (FR-018, SC-006) | send a message whose body has `\e]0;pwned\a`, `\e[31m`, U+202E, U+200B | shown as visible escapes; terminal title and colours unchanged |
| Q12 | Web switcher (US5) | `team board --web` in A | switcher lists A and B; switching shows B's kanban and feed; a link without `p` shows no switcher |

Automated equivalents: unit tests for the model, palette rules, profiles, known projects and
`ConsoleText`; Terminal.Gui views tested headless with its `Terminal.Gui.Testing` input injection
(`IInputInjector`) and `Application.Create(new VirtualTimeProvider())` (task T001 confirms the exact
setup); E2E in `tests/AgentTeam.E2E.Tests/Console*.cs` drive
the console in a pseudo-terminal only for Q2 and Q6 (tmux, skipped where unavailable); Playwright
for Q12.
