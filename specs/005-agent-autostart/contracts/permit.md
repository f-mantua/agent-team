# Contract: `team permit`

One command, two entry points, one decision procedure. Runs as the agent (`TEAM_AGENT` from the
runner's environment, or `--as`).

## Entry points

### `team permit --mcp` (Claude Code)

A stdio MCP server (ModelContextProtocol SDK, stdio transport) with one tool:

- name `approve`; input `{ "tool_name": string, "input": object, "tool_use_id": string }`
  (observed: Claude 2.1.341 sends exactly these);
- result: one text content holding JSON:
  allow `{"behavior":"allow","updatedInput":<input unchanged>}`,
  deny `{"behavior":"deny","message":"<reason>"}`.

Claude calls it only for actions its `--allowedTools` do not cover; permit asks `human`.

### `team permit --copilot-hook` (Copilot CLI)

Reads one JSON object on stdin (event `permissionRequest`), observed with 1.0.117:
`{"hookName":"permissionRequest","sessionId","timestamp","cwd","toolName":"bash","toolInput":{"command":"…"},"permissionSuggestions":[]}`.

Writes one JSON object on stdout and exits 0:
allow `{"behavior":"allow"}`, deny `{"behavior":"deny","message":"<reason>"}`, or **nothing**
(Copilot then applies its own rules; with `--no-ask-user` anything not allowed is denied).

- `AGENT_TEAM_RUNNER` not set → print nothing, exit 0 (sessions not started by a runner).
- Copilot calls this hook also for actions its `--allow-tool` rules allow (observed). So permit
  first matches the request against the agent's `allow` rules (subset below) and prints nothing
  when one matches; otherwise it asks `human`.
- Copilot rule subset matched by permit: `shell`, `shell(<cmd>)`, `shell(<cmd>:*)` against
  `toolInput.command` (first word, or first two for tools that take a subcommand: git, gh, npm,
  pnpm, yarn, cargo, go, pip, mvn, gradle, dotnet), `write`, `write(<glob>)` against
  `toolInput.path`/`fileName`, `<server>` and `<server>(<tool>)` for MCP tools. Any other rule in
  `allow` of a Copilot agent → `validation_error` at `team up`.
- A failure of permit (exception, server down) → print a deny with the reason, exit 0 (never
  rely on Copilot's failure handling).

### `team permit --claude-hook` (Claude Code, only with delegation or autopilot on)

A `PreToolUse` hook that makes Claude ask for actions it would run by itself. It decides nothing:
[010, delegation.md §3](../../010-permission-delegation/contracts/delegation.md).

## Decision procedure (shared)

With delegation or autopilot on, the steps below are replaced by a request to the server
([010, delegation.md §4](../../010-permission-delegation/contracts/delegation.md)).

1. Write `permission.json` in `AGENT_TEAM_RUNNER_DIR` (if set).
2. Send `human` a `question` (thread `perm-<agent>`):
   `Permission request from <agent> (<cli>). Answer yes or no. The request, all of the last line, as the agent wrote it:`
   and on the next line, the last one: `tool "<tool>", input <name>="<value>", <name>="<value>"…, in "<cwd>"`
   (010: nothing in the request can pass for the words around it). Every field of the tool input is shown (HOTFIX-005), in order, as `name="value"` (strings as they
   are, other values as their JSON text; a name outside `[A-Za-z0-9_.-]` is quoted too; no fields:
   `input (none)`). Every value is shown whole, never summarized (PR #15 review 2). Each
   value is JSON-quoted on one line (PR #14): `"` `\` escaped, `\n` `\r` `\t` and every other
   control, format (bidi overrides, zero-width, and supplementary ones such as Unicode tags, as their
   surrogate pair), line/paragraph separator as `\uxxxx`, spaces kept, so the human sees what really
   runs. Nothing is ever cut: a tool name over 100 characters, or a question over 8000 → no question, deny with
   `request too long to show; ask human in a message` (runner log `permission` `by: too_long`).
3. Wait for an `answer` with `replyTo` = that question and `from` = `human` (same polling as
   `team ask --wait`); answers from anyone else are ignored (recorded in the runner log). The
   monotonic deadline is checked before an answer is accepted: one read after it, even a yes, is a
   timeout deny.
4. The whole answer is one yes word (`yes`, `y`, `si`, `sì`, `ok`; case, surrounding spaces and
   trailing `.`/`,`/`!`/`;`/`:` ignored; HOTFIX-005: `yes but not rm` is a no) → allow; any
   other answer → deny with `human said: <answer>`; no answer within `permissionTimeoutMinutes`
   → deny with `no answer from human in N minutes`, and a `status` to `human` in the same thread with
   `replyTo` = the question: `permission question <id> expired: denied` (so it does not stay open in
   human's inbox; the runner sends the same for a question left pending when a turn ends, runner.md).
   The poll reads only the replies to the question (`GET threads/perm-<agent>?replyTo=<id>`,
   server 0.3; T-14), never the whole thread.
   Every call (sending the question, each thread read, the poll delay) uses a token cut at the
   deadline, so a stalled response cannot hold the deny past `permissionTimeoutMinutes`. The
   expired notice is sent only after the deny has been given to the CLI (printed and flushed by the
   hook; returned by the MCP tool), best-effort and bounded to 5 s (PR #14 second review).
5. Clear this question from `permission.json` (only if it still names it: a newer one may be waiting);
   on a timeout deny its id moves to the `expired` list until the notice is sent, and a later question
   keeps that list, so if permit exits first the runner sends every pending notice at turn end (T-14,
   pr-t14 review 2); the file is deleted when no question and no expired id are left; append `{"kind":"runner","event":"permission","questionId","verdict","by"}`
   to the runner log.

## Tests (TDD, before implementation)

- MCP: initialize + tools/list + tools/call against the in-process server; yes / no / timeout /
  answer from another agent.
- Hook: stdin samples recorded in the spike; no `AGENT_TEAM_RUNNER` → empty output; allow-rule
  match → empty output; yes / no / timeout; server down → deny.
- Rule matcher: table-driven cases for each rule form.
