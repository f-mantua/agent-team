# Implementation Plan: Permission delegation and autopilot

**Branch**: `feat/t43-permission-delegation` | **Date**: 2026-12-28 | **Spec**: [spec.md](spec.md)

**Input**: the spec approved by the human on 2026-12-28 (79dac0e), with its six choices.

## Summary

The server gets a permission request with its own state (`lead`, `undo`, `human`, then `allowed`, `denied`
or `blocked`) and decides every change inside one write, so that a block and the end of the undo window
cannot both win. `team permit` classifies the action, creates the request, polls it and passes the final
state to the CLI. When a request reaches the human it becomes a normal `question` to `human`: today's
console, board, phone and `team answer` keep working unchanged.

## Technical Context

**Language/Version**: C# latest, .NET 11, nullable, warnings as errors

**Primary Dependencies**: ASP.NET Core Minimal API, ModelContextProtocol, System.CommandLine, Terminal.Gui 2.6.0; none new

**Storage**: SQLite, migration `0007_permissions.sql`

**Testing**: xUnit v3 on Microsoft Testing Platform, `FakeTimeProvider`, `InMemoryTeamStore`, Playwright for the board

**Target Platform**: Linux, Windows, macOS

**Project Type**: server, CLI and web board in one solution

**Performance Goals**: a request with no available lead reaches the human within 5 s (SC-006); a block shows within the poll of `team permit`

**Constraints**: any failure is a deny; off by default, with no change for projects that do not turn it on (SC-007)

**Scale/Scope**: a few open requests per project

## Constitution Check

| Principle | How the plan meets it |
|---|---|
| I. Protocol-First | The protocol v2 text and the contracts change before the code (T002) |
| II. One Core, thin adapters | States and authority live in `PermissionService` (Core). Classification runs in the runner's `team permit`: it needs the agent's worktree, which the server cannot see |
| III. Agent-Agnostic | Every operation has a REST route, a `team permission` command and an MCP tool |
| IV. TDD | In [tasks.md](tasks.md) each test task comes before its implementation |
| V. Local-First, YAGNI | No new dependency or process |
| VI. Durability | Every change is an append-only event; requests are never deleted |
| VII. Human in Command | Off by default; the human's answer is always final; escalated requests are for the human only |

No violation. Checked again after the design: same result.

## Project Structure

### Documentation

```text
specs/010-permission-delegation/
├── spec.md, plan.md, research.md, data-model.md, quickstart.md, tasks.md
├── contracts/delegation.md      # behaviour, approved with the spec
├── contracts/permissions-api.md # REST, MCP, events
└── checklists/requirements.md
```

### Source Code

```text
src/AgentTeam.Contracts/         Dtos/Permissions.cs, Routes, Errors, YesAnswer.cs
src/AgentTeam.Core/              Services/PermissionService.cs, Domain/Models.cs, Abstractions/IStore.cs
src/AgentTeam.Storage.Sqlite/    Migrations/0007_permissions.sql, Repositories/SqlitePermissionRepository.cs
src/AgentTeam.Server/            Rest/PermissionsEndpoints.cs, Mcp/PermissionTools.cs, PermissionSweep.cs, Board/wwwroot
src/AgentTeam.Cli/               Commands/PermissionCommands.cs, Runner/AgentsFile.cs, Runner/WiderPermissions.cs,
                                 Runner/Permit/{Classifier,ShellReader,PermitDecision}.cs, Console
tests/                           beside each project, plus tests/AgentTeam.E2E.Tests
```

**Structure Decision**: the existing projects; no new one.

## Slices

Each slice is handed off on its own, with its tests green. The feature cannot be turned on before slice 2 is
complete, so a partial merge changes nothing for users.

| Slice | Content | Stories |
|---|---|---|
| 1 | Server side: states, authority, storage, REST, MCP, events | 1, 2, 3 |
| 2 | Runner side: settings, classification, `team permit`, `team permission`, text for leads | 1, 2 |
| 3 | Human side: undo window and log in console and board | 3 |
| 4 | Autopilot | 4 |
| 5 | Settings per agent, own categories, documentation | 5 |

## Complexity Tracking

Nothing to justify.
