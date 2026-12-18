-- Board v2 (specs/007-board-v2/data-model.md): question expiry, answer tokens, runner log.

-- Only on `question` messages (set by `team permit`); null elsewhere. The index on reply_to the open-question
-- query needs (ix_messages_reply_to) exists since 0001.
ALTER TABLE messages ADD COLUMN expires_at TEXT;

-- kind gets a third value `answer` (board link answer token, agent always human); required for `answer`, null otherwise.
ALTER TABLE agent_tokens ADD COLUMN expires_at TEXT;

-- What the runner of an agent reports, as the readable lines `team logs` shows. seq is assigned by the server, increasing per
-- agent; at most 2000 rows per agent (the oldest are deleted in the same transaction as the insert).
CREATE TABLE runner_log_lines (
    project_id TEXT NOT NULL REFERENCES projects(id),
    agent      TEXT NOT NULL,
    seq        INTEGER NOT NULL,
    at         TEXT NOT NULL,
    turn       INTEGER,
    kind       TEXT NOT NULL,   -- cli | runner | gap
    text       TEXT NOT NULL,
    PRIMARY KEY (project_id, agent, seq),
    FOREIGN KEY (project_id, agent) REFERENCES agents(project_id, name) ON DELETE CASCADE
);

-- Turns of the runner of an agent; the last 50 per agent are kept. runner_started_at tells the lives of a runner apart
-- (the turn number starts again at every start).
CREATE TABLE runner_turns (
    project_id        TEXT NOT NULL REFERENCES projects(id),
    agent             TEXT NOT NULL,
    runner_started_at TEXT NOT NULL,
    turn              INTEGER NOT NULL,
    started_at        TEXT NOT NULL,
    ended_at          TEXT,
    outcome           TEXT,
    exit_code         INTEGER,
    cost_usd          TEXT,         -- decimal as text (no precision lost)
    PRIMARY KEY (project_id, agent, runner_started_at, turn),
    FOREIGN KEY (project_id, agent) REFERENCES agents(project_id, name) ON DELETE CASCADE
);
