# Tasks: Agent Autostart (005)

**Input**: [spec.md](spec.md), [plan.md](plan.md), [research.md](research.md),
[contracts/](contracts/). **Strict TDD**: every implementation task follows its failing test;
the test is committed (or at least run) red before the code. Commits show the cycle
(`test: …` red → `feat: …` green → `refactor: …`). `./scripts/check.sh` green before every
handoff.

Owners: **[A]** architect, **[BE]** be-dev, **[FE]** fe-dev, **[QA]** tester.
`[P]` = can run in parallel with the other `[P]` tasks of the same phase.

## Phase 0: Contracts (architect) — done on `feat/005-agent-autostart`

- [x] T001 [A] Spike on Claude Code 2.1.341 and Copilot CLI 1.0.117 → research.md R1–R3, sanitized recordings in `tests/AgentTeam.Cli.Tests/Runner/Recorded/`
- [x] T002 [A] Contracts: agents-file.md, runner.md, adapters.md, permit.md, cli.md
- [x] T003 [A] `src/AgentTeam.Cli/Runner/Contracts.cs` (types only)
- [x] T004 [A] Test → TEAM.md template §12 "If you are managed by `team up`" (+ pointer in §3)

## Phase 1: Foundations (parallel)

### be-dev — board task "005-BE1 Agents file and runner files"

- [x] T010 [BE] [P] Tests `Runner/AgentsFileTests.cs`: valid file with defaults applied; each FR-002 error with its `details.field`; unknown property rejected; workdir relative to project root and must exist; missing file → hint
- [x] T011 [BE] `Runner/AgentsFile.cs`
- [x] T012 [BE] [P] Tests `Runner/RunnerFilesTests.cs`: folder path per project/agent; state.json atomic write/read round trip; `runner.lock` second holder fails and is free after dispose; `session.lock` try/wait; stop request write/read/clear; `agent.json`; log append + rotation at the size limit (size injectable); Unix permissions 700/600
- [x] T013 [BE] `Runner/RunnerFiles.cs`
- [x] T014 [BE] [P] Tests: `AGENT_TEAM_PROJECT` / `AGENT_TEAM_SERVER` resolution order (`--project` > env > config) in `ConfigTests.cs` → `CommandContext.cs`

### fe-dev — board task "005-FE1 Claude and Copilot adapters"

- [x] T020 [FE] [P] Tests `Runner/ClaudeAdapterTests.cs`: turn args per profile (table in adapters.md), create vs resume, model, allow/deny verbatim + base rules, inline mcp-config with team path and `--as`, `MCP_TOOL_TIMEOUT`; attach args; `ParseVersion("2.1.341 (Claude Code)")`; `Summarize` on `claude-first-turn.jsonl` (ok, session id, cost) and on `claude-turn-permission-denied.jsonl`; non-zero exit without result → Failed; `Describe` lines
- [x] T021 [FE] `Runner/Adapters/ClaudeAdapter.cs`
- [x] T022 [FE] [P] Tests `Runner/CopilotAdapterTests.cs`: same matrix with `copilot-first-turn.jsonl` / `copilot-turn-hook-denied.jsonl`; ephemeral lines skipped by `Describe`; `Validate` rejects allow rules outside the permit subset (field `agents[i].allow[j]`); `ParseVersion("GitHub Copilot CLI 1.0.117.")`
- [x] T023 [FE] `Runner/Adapters/CopilotAdapter.cs` + `Adapters.cs` (registry by `Cli`)

### tester — board task "005-QA1 Fake CLI and adapter conformance"

- [x] T030 [QA] [P] `tests/AgentTeam.FakeCli` (console app, in the solution): behaves as `claude` or `copilot` by its invoked name or `--fake-as`; records argv, cwd and selected env vars to a JSONL file named by `FAKE_CLI_LOG`; replays a recording chosen by `FAKE_CLI_SCRIPT` (default: the matching `*-first-turn.jsonl`, with the session id replaced by the one passed); options to exit non-zero, to sleep, to print an auth error, to ignore SIGINT; `--version` prints the real format. Helper to put it on a temp PATH as `claude`/`copilot` (+ `.cmd` shims on Windows)
- [x] T031 [QA] [P] `Runner/AdapterConformanceTests.cs` (theory over every registered adapter, runs once T021/T023 land): every profile yields explicit flags; never `bypassPermissions`/`--allow-all` unless `trusted` + `acceptRisk`; args never contain a single shell string; base `team` rule always present; deny rules always passed

## Phase 2: Core (parallel)

### be-dev — "005-BE2 Runner loop"

- [x] T040 [BE] Tests `Runner/PromptsTests.cs`: first / later / recovery prompts (runner.md), directives first
- [x] T041 [BE] `Runner/Prompts.cs`
- [x] T042 [BE] Tests `Runner/RunnerLoopTests.cs` (fake adapter, fake `IProcessHost`, `FakeTimeProvider`, in-process server from `CliHarness`): message → one turn with create-session, next message → resume same id; busy during turn / idle after; message during a turn → handled by the next turn, never two at once; backoff 30 s/2 min/8 min then `failed` + `bug` to human; `AuthFailed` → `failed` at once; `maxTurnsPerHour` → `paused` + one message to human, resumes when the window allows; turn timeout → interrupted, counts as failure; stop request while waiting → stops ≤ 2 s; stop during a turn → after it; `--now` → cancels the turn; `turnInProgress` at start → one recovery turn with unacked messages; session lock held by someone else → no turn until released; server unreachable → backoff, state shows it; `log.jsonl` events
- [x] T043 [BE] `Runner/RunnerLoop.cs`
- [x] T044 [BE] [P] Tests `Runner/ProcessHostTests.cs` (real processes: `dotnet FakeCli` or the test exe itself): stdout/stderr lines streamed; exit code; cancel → interrupt then tree kill (child of child gone); detached process survives its parent; `ExecutableLocator` finds on PATH (+PATHEXT), reads `--version`
- [x] T045 [BE] `Runner/ProcessHost.cs`, `Runner/ExecutableLocator.cs`, `CliEnvironment.Processes`

### fe-dev — "005-FE2 team permit"

- [x] T050 [FE] Tests `Runner/CopilotRulesTests.cs`: table-driven matches for `shell`, `shell(cmd)`, `shell(cmd:*)`, subcommand tools, `write`, `write(glob)`, MCP rules (permit.md)
- [x] T051 [FE] `Runner/Permit/CopilotRules.cs`
- [x] T052 [FE] Tests `Runner/PermitDecisionTests.cs` (CliHarness server, fake time): question to human in `perm-<agent>` with tool/args/cwd; yes words → allow; other answer → deny with text; answer from another agent ignored; timeout → deny with minutes; `permission.json` written then removed; log event
- [x] T053 [FE] `Runner/Permit/PermitDecision.cs`
- [x] T054 [FE] Tests `PermitCommandTests.cs`: `--copilot-hook` with `copilot-permission-request.json` on stdin: no `AGENT_TEAM_RUNNER` → empty output exit 0; allow-rule match → empty; yes/no/timeout JSON; server down → deny JSON exit 0. `--mcp`: initialize, tools/list, tools/call with `claude-permit-tools-call.json` → allow/deny text JSON
- [x] T055 [FE] `Runner/Permit/PermitMcpServer.cs`, `CopilotHook.cs`, `Commands/PermitCommand.cs`; hook file content builder (adapters.md) used by `up`

## Phase 3: Commands (after Phase 2)

### be-dev — "005-BE3 up, run-agent, stop, restart, runners"

- [x] T060 [BE] Tests `RunnerCommandsTests.cs` (fake IProcessHost for detach): `up` starts one per agent, skips live ones, refuses inside an agent session, validation errors, warns for `trusted`, installs the Copilot hook file (temp `COPILOT_HOME`) only when needed; `stop` (names, `--all`, `--now`); `restart`; `runners` table and `--json` incl. derived `permission`/`attached`; `run-agent` foreground exit codes
- [x] T061 [BE] `Commands/RunnerCommands.cs`, registration in `CliApp.cs`

### fe-dev — "005-FE3 logs, attach, doctor"

- [x] T070 [FE] [P] Tests `LogsCommandTests.cs`: readable lines from a log.jsonl with Claude and Copilot turns; `--turns n`; `--raw`; `-f` follows appended lines until canceled
- [x] T071 [FE] `Commands/LogsCommand.cs`
- [x] T072 [FE] [P] Tests `DoctorCommandTests.cs` (temp PATH with FakeCli): found/missing/too old; per-agent verdict; exit 1; `--json`
- [x] T073 [FE] `Commands/DoctorCommand.cs`
- [x] T074 [FE] Tests `AttachCommandTests.cs` (fake IProcessHost): takes session lock (waits for a held lock and prints it), `--now` writes the interrupt request, runs interactive with the adapter's attach invocation and runner env, releases the lock on exit and on exception, returns the CLI exit code
- [x] T075 [FE] `Commands/AttachCommand.cs`

## Phase 4: End to end (tester) — "005-QA2 E2E"

- [x] T080 [QA] E2E `RunnerScenarioTests.cs` (real server in-process, FakeCli on PATH, real `run-agent` processes): US1 scenarios 1–8 that are observable end to end; SC-002 (turn ≤ 5 s); no turn while attached (SC-006, attach driven through a fake interactive run)
- [x] T081 [QA] E2E dev ↔ tester through two runners (`claude` + `copilot` fakes), no human action (SC-004, US5)
- [x] T082 [QA] Manual check with the real `claude` and `copilot` (one short turn each, permit yes/no); report in the task

## Phase 5: Polish (architect)

- [x] T090 [A] README section "Start the team with `team up`", SECURITY.md (unattended agents, profiles, hook file), ROADMAP (005 done, phase 2/3), `specs/001…/contracts/cli.md` pointer to 005
- [x] T090b [FE] (board task T-9; human chose: SECURITY note + confirmation) Escalation through `agents.json`: an agent with edit rights can change its own profile (e.g. to `trusted` + `acceptRisk`) before the next `up`/`restart`. Decide with the human: SECURITY.md note at minimum; option: `up`/`restart` print the profile of each agent and ask confirmation when it got wider since the last start (stored in state.json)
- [x] T091 [A] Final review, `check.sh --browser` on the integration branch, hand over to the human for `main`

## Dependencies

```text
Phase 0 ─┬─ BE1 (T010–T014) ──┬─ BE2 (T040–T045) ── BE3 (T060–T061) ─┐
         ├─ FE1 (T020–T023) ──┼─ FE2 (T050–T055) ── FE3 (T070–T075) ─┼─ QA2 (T080–T082) ── Polish
         └─ QA1 (T030) ───────┴─ QA1 (T031, after FE1)                ┘
FE3 attach needs BE1 (session lock) and BE2 (ProcessHost); FE2 needs BE1 (agent.json) — until it
lands, PermitDecision takes an AgentSpec parameter.
```
