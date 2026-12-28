-- 010: permission requests that a lead may answer. Closed ones are kept.
CREATE TABLE permissions (
    project_id TEXT NOT NULL, id TEXT NOT NULL, agent TEXT NOT NULL, team TEXT NOT NULL,
    is_open INTEGER NOT NULL, permission_json TEXT NOT NULL,
    PRIMARY KEY(project_id,id)
);
CREATE INDEX ix_permissions_open ON permissions(id) WHERE is_open = 1;
