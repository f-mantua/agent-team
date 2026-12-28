# Data Model: Team Console

No server or database change. Everything below lives in the CLI process or in local files under
the data folder (`AGENT_TEAM_HOME` or `~/.agent-team`, folder `700`, files `600` on Unix).

## Known project (`projects.json`, contracts/known-projects.md)

| Field | Type | Rule |
|---|---|---|
| `projectId` | ULID string | key; listed only if `credentials.json` holds a `human` token for it |
| `name` | string | from `.team/config.json` at the last write |
| `folder` | absolute path | the folder holding `.team/`; resolved with `RealPath` |
| `server` | URL | from `.team/config.json` (`AGENT_TEAM_SERVER` never written here) |
| `lastSeenAt` | UTC | last write |

Derived at runtime (`ProjectState`): `online` (last snapshot or event < 5 s old, stream connected) ·
`connecting` · `offline` (connection failed; last snapshot kept) · `folderNotFound` (folder or its
`.team/config.json` missing; can be forgotten = entry removed from `projects.json`, credentials
untouched) · `mismatch` (the folder's config now holds another project id: shown, never followed).

## Runner view (read-only, from 005 files)

`RunnerView { projectId, agent, state, since, lastTurn {outcome, endedAt, costUsd}, queued
(pendingMessages count), hasSession (sessionCreated), permission? }` — produced by the same code
`team runners` uses (`RunnerFiles` + derived `permission`/`attached`/`stopped (runner gone)`).
Agents listed in `agents.json` without a runner folder show `stopped`.

## Pending permission question

`PendingQuestion { projectId, agent, questionId, tool, request?, since, expiresAt }`: `questionId`,
`tool`, `since` from `permission.json` (`PendingPermission`), `expiresAt` = `since` + the agent's
`permissionTimeoutMinutes`, `request` = the body of the question message `team permit` sent
(`GET /projects/{pid}/messages/{questionId}` with the human token, cached by id; already one line
and escaped by permit, escaped again by `ConsoleText.Safe`). Server offline → `request` absent,
the tool name is shown and the answer keys are disabled (the answer needs the server anyway).
Answerable while `permission.json` still names that `questionId` **and** the answer is accepted by
the server; the console re-reads the file right before sending (FR-005, scenario 3). Ordered by
`since`, oldest first, across all projects.

## Agent profile (contracts/profiles.md)

`AgentProfile { name, builtIn, description, role, cli, model?, permissions, allow[], deny[],
acceptRisk, maxTurnsPerHour?, permissionTimeoutMinutes?, turnTimeoutMinutes?, startingPrompt }`.
`ToAgentEntry(agentName, workdir)` → an `agents.json` entry (all fields except `name`,
`description`, `builtIn`, `startingPrompt`). Validation = the `agents.json` field rules + name
unique across built-in and custom (built-in names reserved), `startingPrompt` 1–8 KiB.

## Console model (in memory)

```
ConsoleModel
  projects: KnownProject → ProjectSnapshot { state, board: BoardViewDto?, feed: MessageDto[≤200],
                                             runners: RunnerView[], error? }
  questions: PendingQuestion[]            (all projects)
  view: Overview | Project(pid, pane: Agents) | Agent(pid, agent, raw: bool) | Feed(pid)
  selection: per view (agent name, task id, question id) — by key, never by index
  paletteHistory: string[≤100]            (session only, never written to disk)
```

The model is the only state that survives an attach (R1, R2); views are rebuilt from it.

## State transitions

**Project connection**: `connecting → online` (snapshot ok) · `online → offline` (stream or
snapshot fails) · `offline → connecting` (backoff 1, 2, 4 … 30 s) · any → `folderNotFound` (folder
check every 10 s).

**Add agent** (`AddAgentRun`, reported step by step):
`validated → worktreeCreated → filesCopied → agentsFileWritten → runnerStarted → joined →
promptSent`. A failure stops at the step reached; the report lists done steps and the command
that would finish the rest by hand.
