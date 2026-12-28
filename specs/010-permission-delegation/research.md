# Research: Permission delegation and autopilot

## R1. Who holds the state

**Decision**: the server, in a table of its own. Every operation first brings the request up to date, then acts,
in one serialized write.

**Rationale**: a block and the end of the window meet in the same place, so exactly one wins (spec, edge cases).

**Alternatives**: messages only, with `team permit` deciding as today. Two processes would each judge the
time, and a late block could look accepted.

## R2. How a request reaches the human

**Decision**: the server sends a `question` to `human` from the agent, in thread `perm-<agent>`, with today's
wording plus the reason. The human's answer to it decides the request.

**Rationale**: console, board, phone and `team answer` work without changes, and the "once only" and expiry
rules of 007 apply.

**Alternatives**: a new list for the human. It would need every surface changed before the first slice is usable.

## R3. When a lead's yes becomes "allowed"

**Decision**: only when the waiting `team permit` asks after the window has ended. The sweep never allows.

**Rationale**: nothing is recorded as allowed if nobody is there to run it. A block that arrives after the
end but before that poll still wins: the safe side.

## R4. An agent that stops waiting, a server that restarts

**Decision**: the server remembers in memory when each request was last polled; 30 s without a poll denies it.
Each request stores the id of the server run that created it; another run denies it.

**Rationale**: an approval never survives a restart, and no start-up step can be forgotten.

## R5. Is a lead available?

**Decision**: a lead is available when no usage hold stops it and one of these is true:

- it is waiting for messages, or was in the last 10 s;
- it was seen in the last 10 s;
- it is busy or has a turn open, and was seen in the last 30 s. During a turn the runner shows a sign of life
  every 10 s (`GET /agents/me`, which only updates "last seen").

This is checked when the request is created and at every sweep (2 s). With no available lead the request goes to the
human.

**Rationale**: a stopped runner stays "idle" for 10 minutes in today's status, which is too long. The 10 s
cover the gap between a wait that ends and the turn that starts. After a crash (`kill -9`, reboot) during a turn, "busy"
and the open turn stay behind; only the signs of life tell that from a long turn.

**Limits**:

- A runner stopped cleanly less than 10 s before a request can delay the human by up to 10 s, plus one sweep.
- A runner that crashed during a turn can delay the human by up to 30 s, plus one sweep.
- After that, the 5 s of SC-006 hold.
- A lead that works without `team up` shows no signs of life: in a turn it counts only for 30 s after its last call to the
  server. The request then goes to the human, never to nobody.

## R6. Where the action is classified

**Decision**: in `team permit`, in the agent's worktree. The server can only make the route stricter (a lead's own
request, no available lead).

**Rationale**: links and real paths can be resolved only there.

**Limit**: `team permit` runs as the agent's user. This is the limit already stated in the spec, assumption 4.

## R7. Reading a shell command

**Decision**: our own reader for a small part of the shell language: words, quotes, `&&`, `||`, `;`, `|`, newline
and plain redirects. Anything else is `unclear`, so the human decides.

**Rationale**: we only need certainty about simple commands. A full parser would be a new dependency and
still could not know what variables hold.

## R8. To check with the real CLIs, in slices 2 and 4

1. **Claude, reads**: whether reading a file in the worktree calls the permission tool. If not, the `secrets`
   category needs deny rules for the credential files when delegation is on.
2. **Claude, mode**: which permission mode asks for edits, so that protected files are seen.
3. **Time limits**: `MCP_TOOL_TIMEOUT` (Claude) and `timeoutSec` (Copilot) must exceed lead limit + undo window
   + human limit. Copilot's is fixed at 121 minutes today, and the maximum becomes 60 + 10 + 120 minutes.
4. **Turn clock**: the runner pauses it only for a real question to `human`, for at most the human limit. It must
   also pause while a request is with the lead or in its undo window.

These are not guessed here: each has a task that comes before the code that depends on it.
