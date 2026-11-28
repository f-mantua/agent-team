-- Schema iniziale (specs/001-team-messaging/data-model.md).
-- Ogni tabella di dominio ha project_id e ogni chiave univoca include project_id.
-- Date: testo ISO-8601 UTC a larghezza fissa (ordinabile). Liste/oggetti: JSON. Enum: stringhe camelCase.

CREATE TABLE projects (
    id             TEXT NOT NULL PRIMARY KEY,
    name           TEXT NOT NULL COLLATE NOCASE UNIQUE,
    root_path      TEXT,
    board_provider TEXT NOT NULL,
    board_settings TEXT NOT NULL DEFAULT '{}',
    created_at     TEXT NOT NULL
);

CREATE TABLE teams (
    project_id TEXT NOT NULL REFERENCES projects(id),
    name       TEXT NOT NULL,
    lead_agent TEXT,
    created_at TEXT NOT NULL,
    PRIMARY KEY (project_id, name)
);

CREATE TABLE agents (
    project_id    TEXT NOT NULL REFERENCES projects(id),
    name          TEXT NOT NULL,
    team          TEXT NOT NULL,
    role          TEXT NOT NULL,
    cli_kind      TEXT NOT NULL,
    manual_status TEXT NOT NULL,
    token_hash    TEXT NOT NULL,
    last_seen_at  TEXT NOT NULL,
    joined_at     TEXT NOT NULL,
    left_at       TEXT,
    PRIMARY KEY (project_id, name),
    FOREIGN KEY (project_id, team) REFERENCES teams(project_id, name)
);
CREATE INDEX ix_agents_token ON agents(token_hash);
CREATE INDEX ix_agents_team ON agents(project_id, team);

-- Append-only: nessun UPDATE/DELETE dal codice.
CREATE TABLE messages (
    project_id       TEXT NOT NULL REFERENCES projects(id),
    id               TEXT NOT NULL,
    protocol_version TEXT NOT NULL,
    from_agent       TEXT NOT NULL,
    to_raw           TEXT NOT NULL,
    recipients       TEXT NOT NULL,
    type             TEXT NOT NULL,
    thread           TEXT NOT NULL,
    reply_to         TEXT,
    priority         TEXT NOT NULL,
    body             TEXT NOT NULL,
    refs             TEXT NOT NULL,
    idempotency_key  TEXT,
    created_at       TEXT NOT NULL,
    PRIMARY KEY (project_id, id)
);
CREATE INDEX ix_messages_thread ON messages(project_id, thread, id);
CREATE INDEX ix_messages_reply_to ON messages(project_id, reply_to) WHERE reply_to IS NOT NULL;
CREATE UNIQUE INDEX ux_messages_idempotency ON messages(project_id, from_agent, idempotency_key)
    WHERE idempotency_key IS NOT NULL;

CREATE TABLE receipts (
    project_id   TEXT NOT NULL,
    message_id   TEXT NOT NULL,
    agent        TEXT NOT NULL,
    delivered_at TEXT,
    acked_at     TEXT,
    PRIMARY KEY (project_id, message_id, agent),
    FOREIGN KEY (project_id, message_id) REFERENCES messages(project_id, id)
);
CREATE INDEX ix_receipts_inbox ON receipts(project_id, agent, acked_at);

CREATE TABLE tasks (
    project_id            TEXT NOT NULL REFERENCES projects(id),
    id                    TEXT NOT NULL,
    number                INTEGER NOT NULL,
    title                 TEXT NOT NULL,
    description           TEXT NOT NULL,
    status                TEXT NOT NULL,
    status_before_blocked TEXT,
    assignee              TEXT,
    team                  TEXT,
    created_by            TEXT NOT NULL,
    refs                  TEXT NOT NULL,
    external_id           TEXT,
    external_url          TEXT,
    version               INTEGER NOT NULL,
    created_at            TEXT NOT NULL,
    updated_at            TEXT NOT NULL,
    PRIMARY KEY (project_id, id),
    UNIQUE (project_id, number)
);
CREATE INDEX ix_tasks_status ON tasks(project_id, status);
CREATE INDEX ix_tasks_assignee ON tasks(project_id, assignee);

CREATE TABLE task_dependencies (
    project_id    TEXT NOT NULL,
    task_id       TEXT NOT NULL,
    depends_on_id TEXT NOT NULL,
    position      INTEGER NOT NULL,
    PRIMARY KEY (project_id, task_id, depends_on_id),
    FOREIGN KEY (project_id, task_id) REFERENCES tasks(project_id, id)
);

CREATE TABLE task_history (
    seq         INTEGER PRIMARY KEY AUTOINCREMENT,
    project_id  TEXT NOT NULL,
    task_id     TEXT NOT NULL,
    at          TEXT NOT NULL,
    actor       TEXT NOT NULL,
    from_status TEXT,
    to_status   TEXT NOT NULL,
    assignee    TEXT,
    reason      TEXT,
    FOREIGN KEY (project_id, task_id) REFERENCES tasks(project_id, id)
);
CREATE INDEX ix_task_history_task ON task_history(project_id, task_id, seq);

CREATE TABLE contracts (
    project_id     TEXT NOT NULL REFERENCES projects(id),
    name           TEXT NOT NULL,
    owner          TEXT NOT NULL,
    description    TEXT,
    latest_version INTEGER NOT NULL,
    created_at     TEXT NOT NULL,
    PRIMARY KEY (project_id, name)
);

-- Immutabili.
CREATE TABLE contract_versions (
    project_id   TEXT NOT NULL,
    name         TEXT NOT NULL,
    version      INTEGER NOT NULL,
    content      TEXT NOT NULL,
    summary      TEXT,
    published_by TEXT NOT NULL,
    published_at TEXT NOT NULL,
    PRIMARY KEY (project_id, name, version),
    FOREIGN KEY (project_id, name) REFERENCES contracts(project_id, name)
);

CREATE TABLE contract_subscriptions (
    project_id    TEXT NOT NULL REFERENCES projects(id),
    name          TEXT NOT NULL,
    agent         TEXT NOT NULL,
    subscribed_at TEXT NOT NULL,
    PRIMARY KEY (project_id, name, agent)
);

CREATE TABLE file_reservations (
    project_id  TEXT NOT NULL REFERENCES projects(id),
    id          TEXT NOT NULL,
    agent       TEXT NOT NULL,
    patterns    TEXT NOT NULL,
    reason      TEXT,
    expires_at  TEXT NOT NULL,
    released_at TEXT,
    created_at  TEXT NOT NULL,
    PRIMARY KEY (project_id, id)
);
CREATE INDEX ix_file_reservations_active ON file_reservations(project_id, expires_at) WHERE released_at IS NULL;

-- Append-only.
CREATE TABLE events (
    project_id TEXT NOT NULL REFERENCES projects(id),
    id         TEXT NOT NULL,
    at         TEXT NOT NULL,
    actor      TEXT NOT NULL,
    kind       TEXT NOT NULL,
    subject_id TEXT,
    data       TEXT,
    PRIMARY KEY (project_id, id)
);
