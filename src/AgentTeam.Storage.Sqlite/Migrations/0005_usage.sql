CREATE TABLE usage_attempts (
    project_id TEXT NOT NULL, agent TEXT NOT NULL, id TEXT NOT NULL,
    start_json TEXT NOT NULL, finish_json TEXT, completed_at TEXT, micro_usd INTEGER,
    PRIMARY KEY(project_id,id)
);
CREATE UNIQUE INDEX ux_open_attempt ON usage_attempts(project_id,agent) WHERE finish_json IS NULL;
CREATE INDEX ix_usage_window ON usage_attempts(project_id,completed_at,agent);
CREATE TABLE usage_sessions (
    project_id TEXT NOT NULL, agent TEXT NOT NULL, provider TEXT NOT NULL, session TEXT NOT NULL,
    high_water INTEGER, context_tokens INTEGER, latest INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY(project_id,agent,provider,session)
);
CREATE TABLE usage_policies (
    project_id TEXT NOT NULL, agent TEXT NOT NULL, policy_json TEXT NOT NULL,
    PRIMARY KEY(project_id,agent)
);
CREATE TABLE usage_holds (
    project_id TEXT NOT NULL, scope TEXT NOT NULL, reason TEXT NOT NULL, retry_at TEXT,
    PRIMARY KEY(project_id,scope,reason)
);
ALTER TABLE receipts ADD COLUMN no_wake INTEGER NOT NULL DEFAULT 0;
