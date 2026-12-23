-- One-use enrollment. The agent need not exist until redemption.
CREATE TABLE invitations (
    project_id TEXT NOT NULL,
    invitation_hash TEXT PRIMARY KEY NOT NULL,
    agent TEXT NOT NULL,
    team TEXT NOT NULL,
    role TEXT NOT NULL,
    expires_at TEXT NOT NULL,
    used_at TEXT,
    FOREIGN KEY(project_id,team) REFERENCES teams(project_id,name)
);

-- A session can own several grants (read, answer, write) on one board device.
CREATE TABLE access_sessions (
    id TEXT NOT NULL PRIMARY KEY,
    project_id TEXT NOT NULL,
    agent TEXT NOT NULL,
    scope TEXT NOT NULL CHECK(scope IN ('human','agent','board')),
    revoked_at TEXT,
    FOREIGN KEY(project_id,agent) REFERENCES agents(project_id,name)
);
CREATE INDEX ix_access_sessions_project ON access_sessions(project_id,agent);
ALTER TABLE agent_tokens ADD COLUMN session_id TEXT REFERENCES access_sessions(id);
CREATE INDEX ix_agent_tokens_session ON agent_tokens(session_id);

-- Legacy links cannot be correlated. Give each a distinct, non-secret public ID.
CREATE TEMP TABLE legacy_sessions AS SELECT token_hash, lower(hex(randomblob(16))) AS id FROM agent_tokens;
CREATE UNIQUE INDEX legacy_hash ON legacy_sessions(token_hash);
INSERT INTO access_sessions(id,project_id,agent,scope)
SELECT l.id,t.project_id,t.agent,
       CASE WHEN t.kind <> 'session' THEN 'board' WHEN t.agent = 'human' THEN 'human' ELSE 'agent' END
FROM agent_tokens t JOIN legacy_sessions l USING(token_hash);
UPDATE agent_tokens SET session_id = (SELECT id FROM legacy_sessions l WHERE l.token_hash = agent_tokens.token_hash);
DROP TABLE legacy_sessions;
-- Keep all seven fractional digits of the UTC timestamp on legacy links.
UPDATE agent_tokens SET expires_at = date(substr(created_at,1,10),'+1 day') || substr(created_at,11)
WHERE kind = 'board' AND expires_at IS NULL;
UPDATE agent_tokens SET expires_at = strftime('%Y-%m-%dT%H:%M:%f0000Z','now','+30 days')
WHERE kind = 'session' AND (expires_at IS NULL OR expires_at > strftime('%Y-%m-%dT%H:%M:%f0000Z','now','+30 days'));

-- Instance administration has no project privileges.
CREATE TABLE instance_admin (
    id INTEGER PRIMARY KEY CHECK(id = 1),
    token_hash TEXT NOT NULL UNIQUE,
    expires_at TEXT NOT NULL
);
