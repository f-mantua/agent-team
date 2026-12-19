# CLI changes (007)

## `team board --web [--answer [--answer-hours N]] [--no-open]`

- `--answer`: also create an answer token (human only; refused inside an agent session as today).
  Prints `Answer link valid until <local time> (revoke: team board --web --revoke).`
- `--answer-hours N`: 1–168, default 8; only with `--answer`.
- `--revoke`: unchanged command (`DELETE` stays 204), now also revokes answer tokens; prints one line:
  `Revoked all board links and answer links of project <name>.` (no per-kind counts).

## `team answer <id> <text>` (behaviour change)

As `human`, on a question addressed to `human`:
- already answered → exit 1, `error[already_answered]: question <id> was already answered by human at <time>.`
- expired → exit 1, `error[question_expired]: question <id> expired at <time> (permission denied).`

## `team permit` (internal)

Sends its question with `expiresAt` (protocol 1.2). Against a 1.1 server the field is dropped and
nothing else changes.

## Runner (internal)

Uploads readable log lines and turn summaries (contracts/rest-api.md). New runner log entry
`{"kind":"runner","event":"log_upload","state":"disabled|resumed","reason"}` when the upload is
switched off (old server) or recovers after an outage. `team logs` output is unchanged.
