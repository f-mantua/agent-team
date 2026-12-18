# Research: Codex runner adapter (008)

## R0 Spike on the real CLI (2026-12-18, codex-cli 0.178.0, architect)

Done in a scratch git repo with `gpt-6.2-sol`, reasoning effort `low`. Results:

1. **Headless turn**: `codex exec --json -s read-only -m <model> -c model_reasoning_effort=<e> "<prompt>"`
   prints JSONL on stdout, exit 0. Events seen:
   `thread.started {thread_id}` (first line) · `turn.started` ·
   `item.started|item.completed` with `item.type` = `agent_message {text, phase: commentary|final_answer}`,
   `tool_call {tool}`, `command_execution {command, aggregated_output, exit_code, status: in_progress|completed|failed}` ·
   `turn.completed {usage: input_tokens, cached_input_tokens, output_tokens, reasoning_output_tokens}`.
   No cost field (subscription). Advisory notes about approvals go to **stderr**.
2. **Session**: the id is chosen **by Codex** (`thread_id`, a UUID-like string), not by the caller.
   `codex exec resume <id> --json …` continues the same thread (it remembered the earlier turn) and
   prints `thread.started` with the same id.
3. **Options on resume**: `exec resume` has no `-s`/`-C`; the sandbox is set with
   `-c sandbox_mode=read-only|workspace-write|danger-full-access`, the folder by the process
   working directory. `-m` and `-c model_reasoning_effort=` work on resume.
4. **Protection**: `workspace-write` → writes in the folder succeed; a write outside fails
   ("Read-only file system") **without asking** (exec mode never prompts: level 1 = refuse).
   Network is **off** by default in `workspace-write` (curl to 127.0.0.1 → exit 7); with
   `-c sandbox_workspace_write.network_access=true` it works.
5. **MCP**: `-c 'mcp_servers.<name>.url="http://127.0.0.1:5199/mcp/<project>"'` gives the agent all
   agent-team tools (listed by the model). MCP runs outside the shell sandbox.
6. **Interactive**: `codex resume <id>` exists (attach). `codex app-server` exists (level 2, not tested).
7. Why manual Codex sessions go offline today: in the TUI a background `team wait` that exits only
   shows "exited; poll to collect" — nothing resumes the model, so the session stays idle and the
   server marks it offline after 10 minutes. The runner solves this (it starts a turn per batch).

## R1 Session id chosen by the CLI

- **Decision**: new adapter member `bool SessionIdFromCli` (true for Codex) and
  `string? SessionIdFrom(string stdoutLine)`. For such CLIs the runner starts the first turn without
  an id, reads `thread.started` while streaming, writes it to `state.json` at once
  (`sessionId`, `sessionCreated: true`, FR-003), and resumes it afterwards. If a resume reports a
  different id, the runner keeps the reported one and logs `session_changed`.
- **Alternatives**: `--ephemeral` + new thread per turn (loses context, rejected); pre-creating a
  thread through app-server (needs level 2).

## R2 Invocation

- First turn: `codex exec --json --ignore-user-config --skip-git-repo-check -C <workdir> -m <model>
  -c model_reasoning_effort=<effort> -c sandbox_mode=<mode> [-c sandbox_workspace_write.network_access=true]
  -c approval_policy=never -c 'mcp_servers.agent-team.url="<server>/mcp/<project>"' "<prompt>"`.
- Resume: `codex exec resume <id>` + the same `--json`, `-m`, `-c …` (no `-C`; working directory =
  workdir).
- `--ignore-user-config` keeps the user's own MCP servers/profiles out (FR-007); auth still comes
  from `CODEX_HOME`. The agent's MCP bearer token: passed like the other adapters do (env var read
  by the server config: `mcp_servers.agent-team.bearer_token_env_var`) — confirm the key in T003.
- **Instructions (FR-008)**: the first-turn prompt starts with the content of the workdir's
  `TEAM.md` (as the other CLIs read it) inside `<team-instructions>`; later turns rely on the
  session. No AGENTS.md is written.

## R3 Profiles → Codex protection

| profile | sandbox_mode | network | notes |
|---|---|---|---|
| readonly | read-only | off | **refused**, same reason as `ask` |
| ask (level 1) | read-only | off | **refused by `agents.json` validation** (architect, tested on 0.178: Codex has no config key for network in read-only, so the team CLI could not reach the server): "use edits" |
| edits | workspace-write | on (team CLI must reach the server) | writable = workdir only |
| trusted | danger-full-access | on | only with `acceptRisk` |

Network on for `edits` is a widening compared with Claude `edits` (which has no network sandbox
at all), so it is acceptable; documented. The agent-team MCP works in every profile.

## R4 Allow / deny rules

- **Decision (MVP)**: Codex exec never asks, so `allow` rules have nothing to auto-approve beyond the
  sandbox; they are accepted and ignored with a `team doctor` note. `deny` rules of the form
  `Bash(<prefix>:*)` map to a Codex exec-policy rule file passed for the run (prefix_rule with
  decision forbidden), other deny forms make `agents.json` invalid naming the field (FR-006).
  T003 confirms how to pass a rules file without loading the user's rules (`--ignore-rules` +
  a project/profile rules path); if not possible, deny rules are refused for Codex in validation.

## R5 Outcome, usage, logs

- `turn.completed` → ok; `turn.failed`/`error` event or non-zero exit → failed with the message;
  canceled → interrupted; stderr/exit text with "login" / "401" / "not logged in" → auth failure.
- Usage: tokens from `turn.completed` (no USD cost) → `TurnReport.CostUsd` null; tokens recorded in
  the runner log line text.
- `Describe`: `agent_message` → `say: <text>`; `command_execution` started → `run: <command>`,
  completed → `exit <code>: <first output line>`; `tool_call` (mcp) → `tool: <name>`;
  `turn.completed` → `usage: in/cached/out tokens`; others skipped. Escaped with `AdapterText.OneLine`.

## R6 Doctor / version / login

Minimum version 0.178.0 (`codex --version` → `codex-cli X.Y.Z`); login check `codex login status`
(exit 0 = logged in).

## R7 Attach, stop, interrupt

Attach: `codex resume <id> -m … -c …` interactive in the workdir. Interrupt: SIGINT as for the
others.

**Verified (fe-dev, T003, real codex-cli 0.178.0)**: SIGINT during a tool call (`sleep 60`) ends
`codex exec` within the timeout, with **no** `turn.completed` / `turn.failed` event; stderr only has
`failed to record rollout items: thread <id> not found`. The thread id had already been printed in
`thread.started`, and `codex exec resume <that id>` afterwards works (new turn, `PONG`). So an
interrupted turn keeps its session: the runner stores the id from `thread.started` as it streams
(R1), and the interruption is reported as `Interrupted` by the runner (cancel), not by the adapter.

## R8 Level 2 (app-server approvals)

Deferred to Phase 5, after the MVP is in use; it needs its own spike (`codex app-server` JSON-RPC
approval requests). If the spike fails, level 2 moves to a later feature (spec Assumptions).
