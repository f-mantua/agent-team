# Feature Specification: Network and phone

**Feature Branch** `feat/004-network-and-phone` · **Created** 2026-12-19 · **Status** Draft
**Input** T-36, ROADMAP 004, board 007 and SECURITY.md

## User Scenarios & Testing

### User Story 1 - Follow and answer from a phone (Priority: P1)

The human scans a private QR code and decides whether a waiting agent may proceed. This is the shortest path to unblock work away from the desk.

**Independent test** Use one project with an open question and a permission request on a phone.

1. **Given** a reachable secure board, **when** I scan a default code, **then** I see live tasks, agents, feed and questions with read-only controls. I can read comments but cannot post them, even with answer access.
2. **Given** an answer-enabled code, **when** I reply or explicitly choose Yes or No after reading the full request, **then** the agent receives my decision once and the question closes.

### User Story 2 - Direct work (Priority: P2)

The human can reorganize work during review without returning to a terminal.

**Independent test** Start with a write-enabled board and one agent.

1. **Given** a new task, **when** I assign it and move it, **then** another viewer sees the same owner, status and history.
2. **Given** a draft directive, **when** I review its project, recipients and text, **then** cancelling sends nothing and confirming delivers a priority directive from human.
3. **Given** two writers viewing the same task, **when** one comments and both reassign from the same version, **then** the comment appears as human, one assignment succeeds and the other writer sees a conflict and the current owner.

### User Story 3 - Admit only invited agents (Priority: P3)

The operator controls project discovery and the human controls team membership to prevent impersonation.

**Independent test** Use a fresh server and two clients.

1. **Given** an admin token, **when** the operator creates and lists projects, **then** both succeed and a project member alone can do neither.
2. **Given** a matching invitation, **when** two clients join concurrently, **then** exactly one joins and only its session can resume that identity.
3. **Given** a repository that changes the server address, **when** a managed command starts, **then** it refuses before sending any credential to the replacement.

### User Story 4 - Contain misuse and recover access (Priority: P4)

The human can disconnect one lost device and keep other work running.

**Independent test** Open two independent board sessions and saturate one.

1. **Given** one session at capacity, **when** another connects, **then** it succeeds and excess work on the first receives retry guidance.
2. **Given** a renewed session, **when** the human revokes it, **then** both old and replacement credentials fail and the other session stays live.

### Edge Cases

- A second phone answering a closed or expired question sees its state. A timeout never approves a permission.
- A disconnected phone shows stale state and refreshes before retry. A conflicting edit preserves the newer change.
- A missing certificate or mismatched public address prevents exposure. An expired or mismatched invitation grants nothing.

## Requirements

### Functional Requirements

- **FR-001** Default installation and Compose MUST stay local and work offline. Compose MUST publish only to host loopback and privately provision the owner from its data volume. Refuse external listening without explicit network mode, TLS and configured host. Reject foreign hosts and cross-site requests even on a private network.
- **FR-002** The human MUST be able to display a project QR and equivalent HTTPS link usable over Tailscale or direct HTTPS. Show powers and expiry before sharing. Never include administrative or full session credentials.
- **FR-003** All 007 views MUST support portrait touch use, live updates and reconnect. Retain separate, optional answer authority and 007 permission deadlines.
- **FR-004** Only explicit human-issued project write access MUST allow board task creation, assignment, comments, moves and confirmed directives under existing rules. Answer and write powers are independent. Changing project or link MUST discard unrelated powers.
- **FR-005** Render team content as text. Never execute it. Preserve human attribution, priority and history. Prevent double submission and report failed or uncertain writes without automatic replay.
- **FR-006** Generate an owner-only admin token on first start or upgrade. Require it to list or create projects. Bootstrap the project human privately. Administration alone MUST NOT authorize directives.
- **FR-007** Only the project human may invite. Require a single-use invitation matching project, name, team and role for each new agent. Reject reserved identities. Resume requires that agent's current credential. Preserve local automated startup.
- **FR-008** Enforce messages per agent per minute and simultaneous waits and event streams per token. Release capacity on completion, disconnect or invalidation.
- **FR-009** Show session identity, scope and expiration without revealing secrets. Support renewal before expiry and individual revocation. End active access on expiry or revocation and retain project-wide board revocation.
- **FR-010** Keep secrets out of shared configuration, history, logs and team messages. Require all admission and resource protections before enabling remote access.
- **FR-011** Bind each credential to an owner-trusted server origin. Repository changes MUST NOT redirect secrets. Managed agents MUST resolve their project without listing projects. Preserve board loading and project switching on upgrade.

### Key Entities

An invitation authorizes one new membership. A session binds one device to an identity or scoped board grant. A project can have multiple independent sessions. An instance administrator controls project provisioning.

## Success Criteria

### Measurable Outcomes

- **SC-001** At 360 and 390 pixels wide, all six views fit without page-level horizontal scrolling. From scan to answering a prepared question takes under 60 seconds on a connected phone.
- **SC-002** In a two-viewer trial, each accepted change appears within two seconds on a healthy local network. Ten double taps yield ten single actions.
- **SC-003** Across 20 simultaneous redemptions one succeeds. No wrong-scope, expired or replayed credential succeeds in the acceptance suite.
- **SC-004** At each configured limit the next operation is refused. Expired or revoked access stops within two seconds without interrupting an independent session.

## Assumptions

Operators provide trusted certificates and connectivity. Anyone who copies a link inherits its powers. Agents sharing the owner's OS account remain trusted. No public hosting, device isolation, native app or offline writes. Priorities express user value. P3 and P4 gate remote release.
