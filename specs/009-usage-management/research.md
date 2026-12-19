# Decisions

- RunnerLoop uploads logs best-effort. Log replay can miss or duplicate charges. Use an idempotent finish request and local pending receipt, retry before another launch. A crashed open attempt becomes incomplete after lock and orphan recovery.
- Project observations show a 330k context can incur 650k cache reads in a turn. Keep reported context separate. Claude session USD needs a persisted high-water mark. Codex lacks USD, so avoid a price table.
- A local retry loop cannot protect sibling runners. Store one Claude hold per project and gate starts centrally. Parse only provider failures matching “You've hit your 5-hour limit · resets <time>”. Resolve time-only values to the next occurrence in the provider zone or configured runner zone. Reject ambiguous DST, nonexistent times and resets beyond five hours plus five minutes of rounding.
- Keep existing info delivery by default. Filtering after inbox pagination could starve work. Filter managed reads before paging, preserving ordinary wait and permit answers.
