-- Pull requests on tasks (specs/011-task-pull-requests/data-model.md). Only new tables: an older server ignores them.

CREATE TABLE pull_requests (
    project_id    TEXT NOT NULL REFERENCES projects(id),
    id            TEXT NOT NULL,
    url           TEXT NOT NULL,   -- normalized: two forms of one address are one row
    repository    TEXT,            -- owner/repo and number: github.com only
    number        INTEGER,
    state         TEXT NOT NULL,   -- unchecked | open | draft | merged | closed
    problem       TEXT,            -- notFound, or null
    merge_commit  TEXT,
    merged_at     TEXT,
    checked_at    TEXT,
    PRIMARY KEY (project_id, id),
    UNIQUE (project_id, url)
);

-- A removed link is a deleted row: the task's history keeps who added and who removed it.
CREATE TABLE task_pull_requests (
    project_id       TEXT NOT NULL REFERENCES projects(id),
    task_id          TEXT NOT NULL,
    pull_request_id  TEXT NOT NULL,
    linked_by        TEXT NOT NULL,
    linked_at        TEXT NOT NULL,
    PRIMARY KEY (project_id, task_id, pull_request_id),
    FOREIGN KEY (project_id, task_id) REFERENCES tasks(project_id, id),
    FOREIGN KEY (project_id, pull_request_id) REFERENCES pull_requests(project_id, id)
);
CREATE INDEX ix_task_pull_requests_pull_request ON task_pull_requests(project_id, pull_request_id);

-- One row per project, made by its first check or by the human's switch.
CREATE TABLE pull_request_checks (
    project_id       TEXT NOT NULL PRIMARY KEY REFERENCES projects(id),
    periodic         INTEGER NOT NULL,
    last_success_at  TEXT,
    last_attempt_at  TEXT,
    last_by          TEXT,
    last_problem     TEXT             -- unreachable | signedOut | ghMissing | unexpected, or null
);
