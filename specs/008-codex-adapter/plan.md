# Implementation Plan: Codex runner adapter

**Branch**: `feat/008-codex-adapter` | **Date**: 2026-12-18 | **Spec**: [spec.md](spec.md)

## Summary

Add a `codex` adapter to the 005 runners so an agent with `"cli": "codex"` is started by `team up`,
woken per message batch with `codex exec --json` (first turn) / `codex exec resume <id>` (later
turns), protected by Codex's sandbox mapped from the permission profile, wired to the agent-team MCP
server, attachable with `codex resume <id>`. Codex chooses the session id, so the runner learns it
from the first event (`thread.started`). Level 2 (approval questions through `codex app-server`)
comes after the MVP. Spike results and decisions: [research.md](research.md).

## Technical Context

**Language/Version**: C# / .NET 11 (AgentTeam.Cli runner and adapters)

**Primary Dependencies**: none new; Codex CLI ≥ 0.178.0 on the user's machine

**Storage**: runner files (`state.json`, `log.jsonl`) as in 005

**Testing**: xUnit adapter tests, adapter conformance tests, FakeCli Codex mode, runner E2E; strict TDD

**Target Platform**: Linux, macOS, Windows (as the runners)

**Project Type**: CLI (runner adapter)

**Performance Goals**: turn starts ≤5 s after a message (SC-002)

**Constraints**: protocol and server unchanged (FR-014); no new committed files in the project (FR-008)

**Scale/Scope**: one adapter (~300 lines) + runner change for CLI-chosen session ids + FakeCli mode

## Constitution Check

| Principle | Status |
|---|---|
| I Protocol-First: no protocol change; adapter contract change (session id from CLI) written in specs/005-agent-autostart/contracts/adapters.md first | PASS |
| II One Core, thin adapters: Codex specifics only in `CodexAdapter` (pure translation); runner change is generic | PASS |
| III Agent-Agnostic: this feature is the principle in action | PASS |
| IV TDD: tests first for every task; FakeCli emulates Codex | PASS |
| V Simplicity: exec mode first, app-server only later | PASS |
| VI Observability: `team logs` lines for Codex events; session changes logged | PASS |
| VII Human in Command: `trusted` only with acceptRisk; level 1 refuses instead of acting | PASS |

## Project Structure

```text
src/AgentTeam.Cli/Runner/Contracts.cs            ICliAdapter: SessionIdFromCli, SessionIdFrom(line); TurnRequest.SessionId nullable on create
src/AgentTeam.Cli/Runner/Adapters/CodexAdapter.cs (new) + Adapters.cs (register)
src/AgentTeam.Cli/Runner/RunnerLoop.cs           record CLI-reported session id while streaming
src/AgentTeam.Cli/Runner/AgentsFile.cs           reasoningEffort field, codex validation
src/AgentTeam.Cli/Commands/DoctorCommand.cs      codex version + login check (if not generic)
tests/AgentTeam.FakeCli/                         codex mode: exec/exec resume JSONL, thread ids
tests/AgentTeam.Cli.Tests/Runner/                CodexAdapterTests, conformance, runner session-from-CLI tests
tests/AgentTeam.E2E.Tests/                       Codex runner scenario with FakeCli
docs / README                                    agents.json codex example, moving an agent to Codex
```

## Owner

fe-dev (runner adapters were fe-dev's in 005). be-dev stays on 007.
