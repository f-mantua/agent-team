# Implementation Plan: Network and phone

**Branch** `feat/004-network-and-phone` · 2026-12-19 · [Spec](spec.md)

## Summary

Ship a coordinated protocol v2 upgrade. Migrate managed project resolution and both board API bases before retiring v1. Establish admission (US3) and bounded sessions (US4) before remote HTTPS exposure (US1). Reuse 007 for the phone MVP. Add optional human writes (US2) last. Keep local operation independent of certificates and connectivity.

## Technical Context

.NET 11, nullable C#, ASP.NET Core Minimal API and MCP, System.CommandLine, SQLite WAL, embedded vanilla JS/CSS. Generate QR locally with a packaged encoder tested in single-file builds. Linux, macOS, Windows and current mobile browsers. Use xUnit, WebApplicationFactory, real TLS subprocess tests and Playwright. Target SC-001–004 for one multi-project server.

## Constitution Check

Before and after design against v1.4.0:

- I–III pass. Commit v2 protocol, DTOs, schema and REST/MCP mappings first. Core owns authorization and transitions across adapters. Preserve CLI and MCP parity for agent operations.
- IV pass by task order. Observe red for every behavior and endpoint/tool contract, then green and refactor. Require E2E and green build before merge.
- V–VII pass. Preserve v1 loopback boundary, offline defaults (Compose generates local TLS material offline) and server-only storage. Keep append-only events, ack and idempotency. Record grant lifecycle by ID without secrets. Only the human delegates decisions. Direct access remains available.

## Project Structure

### Documentation (this feature)

[Research](research.md) · [Data model](data-model.md) · [Interfaces](contracts/network.md) · [Validation](quickstart.md) · [Tasks](tasks.md)

### Source Code (repository root)

Under `src/AgentTeam.*`, Contracts carries DTOs, Core policies, Storage.Sqlite migrations and repositories, Server REST/MCP, TLS and Board/wwwroot, Cli command handling and Runner local enrollment. Mirror in `tests/AgentTeam.*.Tests`.

## Complexity Tracking

No v1 relaxation. Explicit v2 network mode addresses the phone requirement. Instance administration is separate from project repositories. As with 007, privileged owner controls stay out of agent tools to uphold VII. Back up the stopped database and credentials together before migration. Roll back offline with matching binaries and backup.
