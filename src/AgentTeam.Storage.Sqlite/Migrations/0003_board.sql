-- Web board (specs/002-web-board/data-model.md): task comments and board tokens.

-- Immutable remarks on a task; each one is also delivered as a `comment` message.
CREATE TABLE task_comments (
    project_id  TEXT NOT NULL REFERENCES projects(id),
    id          TEXT NOT NULL,
    task_id     TEXT NOT NULL,
    author      TEXT NOT NULL,
    body        TEXT NOT NULL,
    message_id  TEXT,          -- null when nobody had to be notified (human commenting alone)
    created_at  TEXT NOT NULL,
    PRIMARY KEY (project_id, id),
    FOREIGN KEY (project_id, task_id) REFERENCES tasks(project_id, id)
);
CREATE INDEX ix_task_comments_task ON task_comments(project_id, task_id, id);

-- session (from join) | board (from board access, agent always human).
ALTER TABLE agent_tokens ADD COLUMN kind TEXT NOT NULL DEFAULT 'session';
