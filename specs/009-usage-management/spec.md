# Feature Specification: Runner usage and cost management

**Branch** `feat/009-usage-management` · **Created** 2026-12-19 · **Status** Draft · **Input** T-31

## User Scenarios & Testing

### User Story 1 - Find expensive runners (Priority: P1)

A human compares agents in `team runners` and the web board to explain why even short replies consume the shared allowance. Visibility comes first because it informs limits.

**Independent test and acceptance scenarios**

1. Given two Claude turns in one session reporting $2 then $5 cumulative, when the second appears, both views show $5 estimated and two turns, including cache reads in tokens.
2. Given a Codex turn too, when viewing project totals, its tokens count once and $5 is marked partial. An unavailable context remains unknown.
3. Given a turn ending at 23:59 UTC and reported twice after midnight, only the previous day and hour receive its usage, once.

### User Story 2 - Recover from shared exhaustion (Priority: P1)

A human wants unattended work to survive a Claude five-hour limit. Otherwise every affected runner may stop.

**Independent test and acceptance scenarios**

1. Given two Claude runners and one Codex, when Claude reports a reset time, both Claude runners defer new turns and Codex continues. At reset, pending work resumes once per eligible batch.
2. Given an unreadable reset, when time advances, the human sees a manual recovery instruction and no repeated attempts.
3. Given a lost start response and a new shared hold, retrying the same attempt launches no child until release.

### User Story 3 - Bound spending (Priority: P2)

A human sets per-agent limits once measurements are available to contain expensive sessions.

**Independent test and acceptance scenarios**

1. Given 90 of 100 hourly tokens used, when a turn adds 15, it finishes, the human gets one notice and the next turn waits until the limit clears, even across restart.
2. Given a daily $5 cap, when measured cost reaches $5, work pauses until midnight UTC unless another hold remains.
3. Given an agent raises or removes a cap after human review, restart refuses the changed settings and the previous cap stays effective.

### User Story 4 - Start fresh (Priority: P2)

A human retires a large context to reduce repeated input charges.

**Independent test and acceptance scenarios**

1. Given an idle agent, when the human runs `team restart <name> --new-session`, the next turn starts fresh with pending work and unchanged spending history.
2. Given an enabled context threshold, when a busy session exceeds it, rotation occurs once on becoming idle. Default restart keeps the session.
3. Given an agent changes or disables rotation, the approved threshold remains in force until the human approves that exact change.

### User Story 5 - Send quiet updates (Priority: P3)

A sender copies an agent for awareness without paying for an acknowledgement turn. Explicit opt-in protects existing workflows.

**Independent test and acceptance scenario**

1. Given quiet updates alone, when a runner starts or reconnects it stays idle. When a regular message arrives the agent can read and acknowledge the updates.

### Edge Cases

- A duplicate report, counter regression or resumed session with missing history must never inflate totals.
- An acknowledged message stays closed through a hold. A human stop during a hold prevents automatic relaunch.
- A quoted limit in a message cannot pause a team. A task or directive cannot be made quiet.

## Requirements

### Functional Requirements

- **FR-001** Both views MUST show per-agent and project tokens (input, cache reads, cache writes, output and total), estimated USD and turns for the current UTC day, plus trailing-hour turns and latest context in tokens (project maximum). Show measurement time, missing or partial coverage and pause reasons.
- **FR-002** Count each completed attempt once across retries of reporting and restarts. Attribute tokens, cost changes and turns to their original completion time across all windows, including delayed reports. Count overlapping token categories once. Never infer context from repeated reads or assign a price to unpriced usage.
- **FR-003** A confirmed Claude five-hour failure MUST hold all managed Claude agents sharing the project allowance until the announced reset. Preserve unfinished deliveries, let active turns finish, notify the human once and retry pending work automatically. Ambiguous times require explicit human clearance from the local CLI. Recheck active holds immediately before launch even on retries.
- **FR-004** Humans MAY configure positive token or estimated USD caps per agent per UTC clock hour or day. Enforce all enabled caps before every launch, including recovery. Reject unsupported metrics. Raising or removing any cap requires human approval of the exact reviewed settings. Agents cannot override them. Pause on missing required measurements until corrected or the affected window expires.
- **FR-005** On entering a budget hold notify the human once with agent, reason, usage, cap and release condition. Recheck all holds at expiry or configuration reload. Keep stop, inbox, manual access and directive priority available.
- **FR-006** Only the human may request a fresh session or enable idle rotation above a positive context threshold. Every rotation policy change requires the same exact human approval. Respect session ownership and active work, preserve identity, permissions, tasks, pending messages and budgets. Supply pending IDs and task references at next start. Skip automatic rotation on unknown context.
- **FR-007** Support explicit `--no-wake` for info only. Preserve normal history, inbox, acknowledgement and manual waiting behavior. Quiet messages alone MUST never trigger managed turns or obstruct actionable deliveries.

### Key Entities

A turn records one attempt and its measurements. An agent policy defines caps and rotation. A hold records scope, cause and release condition. A message carries wake intent.

## Success Criteria

### Measurable Outcomes

- **SC-001** Within one refresh after reporting, a human can identify the highest token consumer and reconcile both views exactly with a mixed ten-turn sample.
- **SC-002** Across restart, zero launches occur under an active hold. Eligible queued work starts within 60 seconds of release on a healthy idle runner.
- **SC-003** Ten above-threshold idle transitions each retire one distinct session with zero lost open messages.
- **SC-004** 500 quiet updates cost zero additional turns and the next actionable message reaches the agent within 60 seconds under normal conditions.

## Assumptions

One Claude allowance per project. Reporting starts at upgrade. Estimates are informational and caps can overshoot by one running turn. Excludes billing reconciliation, external sessions, task-level attribution, model recommendations and generated summaries.
