-- Multiple session tokens per agent: an agent uses MCP and the CLI (team wait) together.
CREATE TABLE agent_tokens (
    project_id  TEXT NOT NULL REFERENCES projects(id),
    agent       TEXT NOT NULL,
    token_hash  TEXT NOT NULL PRIMARY KEY,
    created_at  TEXT NOT NULL,
    FOREIGN KEY (project_id, agent) REFERENCES agents(project_id, name)
);
CREATE INDEX ix_agent_tokens_agent ON agent_tokens(project_id, agent);

INSERT INTO agent_tokens (project_id, agent, token_hash, created_at)
SELECT project_id, name, token_hash, joined_at FROM agents WHERE left_at IS NULL;
