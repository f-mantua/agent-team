# Data model

All records belong to one project. Use existing agent identity and UTC timestamps.

| Field | Rule |
| --- | --- |
| Attempt.id | Runner-generated ULID unique per project, reused on transport retry only |
| Attempt.state | Open → completed, failed or incomplete once. At most one open per agent |
| Attempt.completedAt | UTC instant captured at turn end and persisted with finish. Immutable on replay. For an incomplete attempt lacking a receipt, use the first recovery observation and mark coverage partial |
| Attempt.tokens | Nullable nonnegative counts. Claude adds fresh input, cache creation, reads and output. For inclusive Codex input subtract cached subset before adding it separately. Invalid breakdown stays unknown |
| Attempt.usd | Nullable nonnegative decimal delta, stored as integer microdollars after rounding cumulative values |
| Session.highWater | Per agent, provider and session. Start at zero for known new sessions. First resumed sample without baseline establishes it with unknown delta. Regression yields unknown and retains maximum |
| Session.context | Latest explicit nonnegative context count or unknown, cleared on rotation |
| Policy.caps | Optional positive whole tokens or USD to six decimals per UTC hour/day, supported metrics only |
| Policy.rotateAbove | Optional positive integer tokens |
| Hold.release | UTC instant or manual for unknown reset. Unique active reason per agent budget window or project Claude allowance |
| Delivery.noWake | Immutable boolean default false, true only on explicit info sends |

Index attempts by project, agent and completedAt. Include failed billable attempts. Aggregate half-open UTC windows by completedAt, including budget windows. Count trailing-hour turns by the same timestamp. Missing samples flag partial totals, all missing means unknown. A hold blocks admission until every reason clears. A deferred pre-launch reservation produces no completed attempt or charge. Only the human-approved policy snapshot is authoritative. Record transitions and human notices atomically.
