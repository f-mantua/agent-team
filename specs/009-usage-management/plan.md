# Implementation Plan: Runner usage and cost management

**Branch** `feat/009-usage-management` · 2026-12-19 · [Spec](spec.md)

## Summary

Record a durable attempt before launching a child, then settle it from normalized provider results. Core combines accounting and launch checks so recovery and normal turns obey the same limits. Deliver visibility first, then shared holds, budgets, rotation and quiet delivery.

## Technical Context

C# / .NET 11, System.CommandLine, ASP.NET Core REST and MCP, SQLite WAL, existing browser JS. No new dependencies. Test with xUnit, WebApplicationFactory, FakeCli and controlled UTC clocks on Linux, Windows and macOS. Target one local server with isolated projects, one active attempt per agent, indexed daily reads and release within 60 seconds. Keep runner control responsive while offline.

## Constitution Check

Before and after design, I–VII pass under these gates.

- Commit versioned protocol, DTOs and schema before parallel work. Core owns rules and project-scoped repositories. Only the server writes SQLite.
- CLI and MCP share messaging and reporting. Host process lifecycle stays human-local as in 005. McpSession binds joined agents only. Reserve policy writes and manual clearance for authenticated human CLI operations.
- Red tests before code, contract tests per REST and MCP surface, E2E per story. Preserve append-only messages, explicit ack, watch events, directives and human attach. No external service required.

## Project Structure

### Documentation (this feature)

[Research](research.md) · [Data model](data-model.md) · [Interfaces](contracts/usage.md) · [Validation](quickstart.md) · [Tasks](tasks.md)

### Source code (repository root)

Under `src/AgentTeam.*`, Contracts defines wire types, Core/Services evaluates usage and eligibility, Storage.Sqlite persists both, Server hosts Rest, Mcp and Board. Cli/Runner translates events and controls children, Runner shares status with Cli/Commands. Mirror in `tests/AgentTeam.*`.

## Complexity Tracking

MigrationRunner keys migrations by number. Feature 009 lands first with 0005_usage.sql. Feature 004 must use 0006. Verify upgrades from 0004 and from an existing 0005 database when integrating 0006.

Reuse 005 locking, 007 board access and 008 session discovery.
