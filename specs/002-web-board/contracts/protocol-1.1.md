# Protocol 1.1 changes (002)

To be applied to `docs/protocol/v1.md` (normative) before the code (constitution I). All changes are
backward compatible (MINOR).

1. **§3 Message types**: add `comment` — a remark on a task. A `comment` message MUST carry a
   `task` reference and SHOULD be in thread `task-<number>`.
2. **New §5a Task comments**:
   - Any project member MAY comment on an existing task. Comments are immutable.
   - The server MUST deliver each comment as one `comment` message to the task's assignee, the lead
     of the task's team and the authors of earlier comments on the task, excluding the author and
     without duplicates; if nobody remains and the author is not `human`, to `human`.
   - Comments MUST be listable per task in chronological order.
3. **§4/§7 Human-only reads**: the human MAY read all messages of the project (feed) and the board
   view; other agents MUST receive `human_only` for those operations. Reading the feed MUST NOT
   change delivery or acknowledgement state.
4. **§7 Tokens**: the human MAY hold revocable *board* tokens in addition to session tokens.
5. **§9**: current version `1.1`; messages created before keep `protocolVersion: "1.0"`.
6. **Errors**: add `human_only` (403, exit 3).
7. `message.schema.json`: `type` enum gains `comment`; `protocolVersion` pattern accepts `1.0` and
   `1.1`.
