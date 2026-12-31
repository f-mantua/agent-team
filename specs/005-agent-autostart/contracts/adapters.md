# Contract: CLI adapters

An adapter turns an `AgentSpec` and a turn into a process invocation, and the CLI's output into
runner facts. Interface: `src/AgentTeam.Cli/Runner/Contracts.cs` (`ICliAdapter`), committed in
Phase 0. Adapters are pure (no process, no I/O): unit-tested on arguments and on recorded output
in `tests/AgentTeam.Cli.Tests/Runner/Recorded/` (captured in the spike, see research.md).

## Provider descriptor

Every `ICliAdapter` must implement `ProviderDescriptor Descriptor { get; }`, including test
doubles. Wrappers forward the wrapped adapter’s descriptor. The record is defined in
`src/AgentTeam.Cli/Runner/Adapters/ProviderDescriptor.cs`.

| Member | Contract |
|---|---|
| `Id` | Unique, case-sensitive key in `Adapters.Find` and the default value of `ICliAdapter.Cli`. |
| `Kind` | `CliKind` used when joining. `RunnerCommands.KindOf` returns `CliKind.Other` for unknown IDs. |
| `Session` | `SessionIdSource.Runner` for Claude and Copilot, `SessionIdSource.Cli` for Codex. |
| `CanAskPermission` | Claude and Copilot can ask during a turn. When false, both lead and autopilot delegation must be off. |
| `SupportsReasoningEffort` | Allows the `reasoningEffort` setting. Defaults to false. Only Codex enables it. |
| `RequiresCopilotHook` | Installs the Copilot hook for `ask` and `edits` profiles. Defaults to false. Only Copilot enables it. |

Register the adapter in `Adapters.All`. Keep command-line flags and output parsing in the adapter.

## Common rules

- Arguments are a list (`ProcessStartInfo.ArgumentList`), never a shell string.
- Every turn passes the profile's flags explicitly (FR-021), the model if set, and the session
  (`--session-id <uuid>` on the creating turn, `--resume <uuid>` afterwards).
- Base allow rules always added (agents talk to the team through the `team` CLI):
  Claude: `Bash(team --as <name> <sub>:*)` for each protocol subcommand (status, members, busy,
  idle, send, inbox, ack, thread, ask, answer, board, task, contract show/list/subscribe, reserve,
  release, reservations, pr list (011; not `pr check`), permission list/approve/deny/escalate (010; `block` is the human's); any other `team` command asks) and `Read(./**)` (reading inside the working
  folder; Claude applies Read rules to Glob and Grep, `Glob(path)`/`Grep(path)` rules are not
  matched, so reading elsewhere asks); Copilot `shell(team:*)` (Copilot's
  shell rules name a command and at most its first subcommand, so they cannot be narrowed to
  `team --as <name>`: the CLI's own guard refuses any other `--as` inside an agent session,
  HOTFIX-005).
- `SessionIdFromCli` defaults to `Descriptor.Session == SessionIdSource.Cli` (008).
  When true, the creating turn gets an empty `TurnRequest.SessionId`. The adapter implements
  `SessionIdFrom(stdoutLine)` to extract the ID (Codex `thread_id`). The runner stores it in
  `state.json` immediately (`sessionCreated: true`) and resumes it afterwards. A resume that
  reports another ID replaces it (`session_changed` in the runner log). When the runner chooses
  the ID, `SessionIdFrom` can keep its default return value of null.
- `ExtraEnvironment`: Claude `MCP_TOOL_TIMEOUT` and `CLAUDE_CODE_MCP_TOOL_IDLE_TIMEOUT` = (permissionTimeoutMinutes + 1) × 60 000 ms.

## Claude Code (minimum version 2.1.0)

Turn: `claude -p <prompt> --output-format stream-json --verbose <session> <profile flags>
[--model m] --mcp-config <json> --strict-mcp-config`

- `<session>`: `--session-id <uuid>` (creating) or `--resume <uuid>`.
- `--mcp-config` is inline JSON:
  `{"mcpServers":{"team-permit":{"command":"<path of team>","args":["permit","--mcp","--as","<name>"]}}}`.
  `--strict-mcp-config` keeps the user's other MCP servers and connectors (mail, drive, …) away
  from unattended agents; agents use the `team` CLI.

| Profile | Flags |
|---|---|
| `ask` | `--permission-mode default --allowedTools <base+allow> [--disallowedTools <deny>] --permission-prompt-tool mcp__team-permit__approve` |
| `edits` | as `ask` with `--permission-mode acceptEdits` |
| `readonly` | `--permission-mode dontAsk --allowedTools <base>` (no permit) |
| `trusted` | `--permission-mode bypassPermissions` (+ deny rules) |

Output (stream-json, one object per line), observed with 2.1.341:

| Line | Use |
|---|---|
| `{"type":"system","subtype":"init","session_id",…}` | session id check (must equal ours) |
| `{"type":"assistant","message":{"content":[{type:"text"|"tool_use"|"thinking"…}]}}` | log lines: text, `tool_use` name + input |
| `{"type":"user","message":{"content":[{"type":"tool_result","is_error"…}]}}` | log: tool result ok/error |
| `{"type":"result","subtype":"success"|…,"is_error","result","total_cost_usd","permission_denials":[…],"session_id"}` | turn outcome, cost, denials |

Attach: `claude --resume <uuid> <profile flags> [--model m] --mcp-config <json> --strict-mcp-config`
(no `-p`, no output format).

Auth failure: exit ≠ 0 and output/stderr containing `Invalid API key`, `Please run /login`,
`authentication_error`, or `"error":"authentication_failed"` → `auth_failed`.

## GitHub Copilot CLI (minimum version 1.0.100)

Turn: `copilot -p <prompt> --output-format json --no-ask-user <session> <profile flags> [--model m]`

- `<session>`: `--session-id=<uuid>` (creating) or `--resume=<uuid>`.

| Profile | Flags | Hook |
|---|---|---|
| `ask` | `--allow-tool=<rule>` for each base and `allow` rule, one per flag (deny rules as `--deny-tool=<rule>`) | permit matches `allow` and prints nothing (Copilot's own `--allow-tool` then lets it run), asks `human` for the rest |
| `edits` | as `ask` + `--allow-tool write` | as `ask` |
| `readonly` | `--available-tools view grep glob bash` + `--allow-tool shell(team:*)` (tool names to confirm on a real turn, T082) | none (permit answers nothing → denied) |
| `trusted` | `--allow-all` (+ deny rules) | none |

Output (JSONL), observed with 1.0.117:

| Line | Use |
|---|---|
| `{"type":"session.start","data":{"sessionId",…}}` / `session.resume` | session id check |
| `{"type":"assistant.message","data":{"content","toolRequests":[…]}}` | log: text |
| `{"type":"tool.execution_start","data":{"toolName","arguments"}}` | log: tool call |
| `{"type":"tool.execution_complete","data":{"success","error":{"message"}}}` | log: tool result |
| `{"type":"result","sessionId","exitCode","usage":{"premiumRequests",…}}` | turn outcome, usage |
| lines with `"ephemeral":true` | ignored by `logs` (deltas, status) |

Attach: `copilot --resume=<uuid> <profile flags> [--model m]`.

Hook file (installed by `team up`, FR-025) — `$COPILOT_HOME/hooks/agent-team.json` or
`~/.copilot/hooks/agent-team.json`:

```json
{ "version": 1,
  "hooks": { "permissionRequest": [
    { "type": "command", "bash": "'<path of team>' permit --copilot-hook",
      "powershell": "& '<path of team>' permit --copilot-hook", "timeoutSec": 11460 } ] } }
```

`timeoutSec` = 11460 fixed ((60 + 10 + 120 + 1) × 60: the maximum lead limit and undo window of
feature 010, and the maximum `permissionTimeoutMinutes`), so the
file is the same for every project; permit answers at each agent's own timeout. The hook runs for
every session of the user: permit does nothing unless `AGENT_TEAM_RUNNER=1`.

## Rule safety (both adapters)

`allow` / `deny` rules are data, never options. `Validate` MUST reject (field `allow[j]` /
`deny[j]`) any rule that is empty, starts with `-`, or contains a control character (newline,
NUL, …). `BuildTurn` / `BuildAttach` throw on such a rule even if `Validate` was skipped. Copilot
passes rules as `--allow-tool=<rule>` / `--deny-tool=<rule>` (one token each). The same applies to
`model` (field `model`: empty when set, leading `-`, control characters → error). The prompt never
starts with `-` (prompts in runner.md always begin with fixed text). Found by the
conformance suite: Claude's `--allowedTools` / `--disallowedTools` are variadic, so a rule
`--permission-mode=bypassPermissions` would end the list and become a flag.

## Validation errors

`Validate` returns fields relative to the agent (`allow[2]`, `acceptRisk`); `AgentsFile` / `team up`
prefix them with `agents[i].`. `BuildTurn` / `BuildAttach` throw for an agent that does not
validate (callers validate first).

## Describe (for `team logs`)

`Describe(line) → string?`: one readable line or null (skip). Examples:
`tool Bash: dotnet test`, `tool ok`, `tool error: Permission denied …`, `say: The build is green…`
(first 200 characters), `result: success, est. API cost $0.08, 3 turns, 1 denied` (`total_cost_usd` / `costUsd` is an
estimate at API prices, not a charge: a subscription login pays nothing extra; `team runners` shows it
the same way), `result: exit 0, 2 premium requests`.
