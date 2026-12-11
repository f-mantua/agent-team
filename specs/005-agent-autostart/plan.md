# Implementation Plan: Agent Autostart

**Branch**: `feat/005-agent-autostart` | **Date**: 2026-12-11 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `/specs/005-agent-autostart/spec.md`

## Summary

A runner per agent (`team run-agent`, started detached by `team up`) waits for messages
in-process and runs the agent's CLI headless, one turn per batch of messages, on a session id it
chose. Adapters translate an `AgentSpec` into CLI arguments and the CLI's output into facts;
`team permit` turns permission prompts into `question`/`answer` with `human`. Everything is in the
CLI project; protocol 1.1, the server and the board are unchanged. Spike results in
[research.md](research.md).

## Technical Context

**Language/Version**: C# / .NET 11 (CLI and tests).

**Primary Dependencies**: System.CommandLine (existing); ModelContextProtocol 2.4.1 (stdio server
for `team permit --mcp`; already in `Directory.Packages.props`). No new package otherwise.

**Storage**: none on the server; local files in `~/.agent-team/runners/` (contracts/runner.md).

**Testing**: xUnit v3. Unit tests with fakes (`IProcessHost`, `ICliAdapter`, `TimeProvider`)
in `tests/AgentTeam.Cli.Tests/Runner/`; adapters against recorded output
(`Runner/Recorded/`); E2E in `tests/AgentTeam.E2E.Tests` with a fake CLI executable
(`tests/AgentTeam.FakeCli`) put on PATH as `claude` / `copilot`.

**Target Platform**: Linux (incl. WSL), macOS, Windows (process detach/kill differ: research R5).

**Performance Goals**: turn starts ≤ 5 s after a message (SC-002); `up` of 4 agents ≤ 10 s.

**Constraints**: no model turn while waiting; never two processes on one session; explicit
permission flags on every turn.

## Constitution Check

| Principle | Status |
|---|---|
| I Protocol-First | Protocol unchanged; no new message type (permissions use `question`/`answer`). |
| II One Core, thin adapters | No domain rule moves into the CLI: the runner is a client of the existing operations. Runner logic is local process orchestration, not team domain logic. |
| III Agent-Agnostic | Adapters per CLI behind `ICliAdapter`; waking is still `wait` (in-process); Copilot hook is an optional optimisation of permissions, not of waking. TEAM.md §12 tells any CLI what to do. |
| IV TDD | Every task in tasks.md is test-first; adapters are pure and tested on recorded output; E2E for US1, US2, US5. |
| V Local-First, Simplicity | No supervisor (R5); files instead of a new service. |
| VI Durability/Observability | Runner events in `log.jsonl`; `team runners`, `team logs`. Messages untouched. |
| VII Human in Command | `attach` (US2), `stop --now`, permissions to `human`, directives first in prompts. |

## Project Structure

```text
src/AgentTeam.Cli/
  Runner/
    Contracts.cs            (architect, Phase 0) AgentSpec, ICliAdapter, IProcessHost, records
    AgentsFile.cs           (be-dev)  load + validate .team/agents.json
    RunnerFiles.cs          (be-dev)  folder, state.json, locks, stop request, agent.json, log.jsonl
    RunnerLoop.cs           (be-dev)  recovery → wait → turn → backoff/limits
    Prompts.cs              (be-dev)  first / later / recovery prompts
    ProcessHost.cs          (be-dev)  real IProcessHost (detach, interrupt, tree kill)
    ExecutableLocator.cs    (be-dev)  PATH (+PATHEXT) lookup, `--version`
    Adapters/ClaudeAdapter.cs, CopilotAdapter.cs, Adapters.cs (registry)   (fe-dev)
    Permit/PermitDecision.cs, CopilotRules.cs, PermitMcpServer.cs, CopilotHook.cs (fe-dev)
  Commands/
    RunnerCommands.cs       (be-dev)  up, run-agent, stop, restart, runners
    LogsCommand.cs, AttachCommand.cs, DoctorCommand.cs, PermitCommand.cs   (fe-dev)
  Templates/TEAM.md         (architect, Phase 0) §12
tests/
  AgentTeam.Cli.Tests/Runner/…   unit tests (owner of the code under test writes them, test first)
  AgentTeam.Cli.Tests/Runner/Recorded/   (architect, Phase 0) spike recordings
  AgentTeam.FakeCli/             (tester) fake `claude`/`copilot`
  AgentTeam.E2E.Tests/Runner*.cs (tester)
```

Shared edits: `CliApp.cs` (command registration: one line per command, conflicts resolved at
integration), `CommandContext.cs` (be-dev only: `AGENT_TEAM_PROJECT`/`AGENT_TEAM_SERVER`),
`CliEnvironment.cs` (be-dev only: `IProcessHost Processes`, adapter registry, `TeamExecutable`).

## Work split and branches

Integration branch `feat/005-agent-autostart` (Phase 0 committed there). Each agent works on its
own branch from it, in its own worktree, and hands off to the tester; the architect merges into
the integration branch after review; the human merges into `main`.

| Agent | Branch prefix | Owns |
|---|---|---|
| be-dev | `feat/005-be-*` | AgentsFile, RunnerFiles, RunnerLoop, Prompts, ProcessHost, ExecutableLocator, RunnerCommands, env-var project resolution |
| fe-dev | `feat/005-fe-*` | adapters, permit, logs, attach, doctor |
| tester | `test/005-*` | FakeCli, adapter conformance suite, E2E, verification of every handoff |
| architect | `feat/005-agent-autostart` | contracts, reviews, integration, TEAM.md, README/ROADMAP at the end |

## Complexity Tracking

| Item | Why needed | Simpler alternative rejected because |
|---|---|---|
| Process detach / tree kill per OS | runners must outlive `team up`; `stop --now` must not leave orphans | a supervisor process would add a long-lived component and a single point of failure |
| Copilot rule matcher in permit | Copilot calls the permission hook also for allowed actions (R3) | `preToolUse` lets a timed-out hook run the tool; per-agent `COPILOT_HOME` would move login and sessions |
| Session file lock | two processes on one Claude session lose messages | trusting the human not to resume by hand is not enough for attach vs runner |
