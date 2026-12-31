using Microsoft.Data.Sqlite;
using static AgentTeam.Storage.Sqlite.Tests.RawSql;

namespace AgentTeam.Storage.Sqlite.Tests;

public sealed class MigrationsTests : IDisposable
{
    internal const int Latest = 10;
    private static readonly string[] AllVersions = ["1", "2", "3", "4", "5", "6", "7", "8", "9", "10"];

    private readonly TempDataDir _dir = new();

    // Domain tables from data-model.md: all of them must have project_id.
    private static readonly string[] DomainTables =
    [
        "teams", "agents", "messages", "receipts", "tasks", "task_dependencies", "task_history",
        "contracts", "contract_versions", "contract_subscriptions", "file_reservations", "events", "agent_tokens",
        "task_comments", "runner_log_lines", "runner_turns", "usage_attempts", "usage_sessions", "usage_policies", "usage_holds", "access_sessions", "invitations", "permissions",
        "pull_requests", "task_pull_requests", "pull_request_checks",
    ];

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task First_start_creates_database_in_missing_data_dir_with_wal()
    {
        Assert.False(Directory.Exists(_dir.Path));
        await using (new SqliteTeamStore(_dir.Path))
        {
        }

        Assert.True(File.Exists(_dir.DatabasePath));
        using var c = OpenRaw(_dir);
        Assert.Equal("wal", Strings(c, "PRAGMA journal_mode").Single());
        Assert.Equal(AllVersions, Strings(c, "SELECT version FROM schema_migrations ORDER BY version"));
    }

    [Fact]
    public async Task Schema_contains_all_domain_tables_with_project_id()
    {
        await using (new SqliteTeamStore(_dir.Path))
        {
        }

        using var c = OpenRaw(_dir);
        var tables = Strings(c, "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%'");
        Assert.Contains("projects", tables);
        Assert.Contains("schema_migrations", tables);
        foreach (var table in DomainTables)
        {
            Assert.Contains(table, tables);
            Assert.Contains("project_id", Strings(c, $"SELECT name FROM pragma_table_info('{table}')"));
        }
        // No domain table missing from the list.
        Assert.Empty(tables.Except(DomainTables).Except(["projects", "schema_migrations", "instance_admin"]));
    }

    [Fact]
    public async Task Second_start_is_idempotent()
    {
        await using (new SqliteTeamStore(_dir.Path))
        {
        }
        await using (new SqliteTeamStore(_dir.Path))
        {
        }

        using var c = OpenRaw(_dir);
        Assert.Equal(AllVersions, Strings(c, "SELECT version FROM schema_migrations ORDER BY version"));
    }

    /// <summary>007 T002: messages.expires_at, agent_tokens.expires_at, runner_log_lines and runner_turns; data of 0003 stays.</summary>
    [Fact]
    public void Migration_0004_upgrades_a_0003_database_keeping_its_data()
    {
        using var c = OpenAsLeftBy(3);
        Exec(c, """
            INSERT INTO projects (id, name, board_provider, created_at) VALUES ('p1', 'shop', 'local', 't');
            INSERT INTO teams (project_id, name, created_at) VALUES ('p1', 'default', 't');
            INSERT INTO agents (project_id, name, team, role, cli_kind, manual_status, token_hash, last_seen_at, joined_at)
                VALUES ('p1', 'human', 'default', 'human', 'human', 'idle', 'h1', 't', 't');
            INSERT INTO agent_tokens (project_id, agent, token_hash, created_at, kind) VALUES ('p1', 'human', 'h1', 't', 'board');
            INSERT INTO messages (project_id, id, protocol_version, from_agent, to_raw, recipients, type, thread, priority, body, refs, created_at)
                VALUES ('p1', 'm1', '1.1', 'human', '[]', '[]', 'question', 't', 'normal', 'b', '[]', 't');
            """);

        Assert.Equal(Latest - 3, MigrationRunner.Apply(c));

        Assert.Equal(["board"], Strings(c, "SELECT kind FROM agent_tokens"));
        Assert.Equal([""], Strings(c, "SELECT COALESCE(expires_at, '') FROM agent_tokens"));
        Assert.Equal([""], Strings(c, "SELECT COALESCE(expires_at, '') FROM messages"));
        Assert.Equal(["m1"], Strings(c, "SELECT id FROM messages"));
        Assert.Equal(
            ["project_id", "agent", "seq", "at", "turn", "kind", "text"],
            Strings(c, "SELECT name FROM pragma_table_info('runner_log_lines')"));
        Assert.Equal(
            ["project_id", "agent", "runner_started_at", "turn", "started_at", "ended_at", "outcome", "exit_code", "cost_usd"],
            Strings(c, "SELECT name FROM pragma_table_info('runner_turns')"));
        var indexes = Strings(c, "SELECT name FROM sqlite_master WHERE type = 'index'");
        Assert.Contains("ix_messages_reply_to", indexes); // from 0001, used by the open-question query
    }

    [Fact]
    public void Migration_0003_upgrades_a_0002_database_keeping_its_tokens_as_session_tokens()
    {
        // A database as left by 001: migrations 1 and 2 applied, one agent with a token.
        using var c = OpenAsLeftBy(2);
        Exec(c, """
            INSERT INTO projects (id, name, board_provider, created_at) VALUES ('p1', 'shop', 'local', 't');
            INSERT INTO teams (project_id, name, created_at) VALUES ('p1', 'default', 't');
            INSERT INTO agents (project_id, name, team, role, cli_kind, manual_status, token_hash, last_seen_at, joined_at)
                VALUES ('p1', 'human', 'default', 'human', 'human', 'idle', 'h1', 't', 't');
            INSERT INTO agent_tokens (project_id, agent, token_hash, created_at) VALUES ('p1', 'human', 'h1', 't');
            """);

        Assert.Equal(Latest - 2, MigrationRunner.Apply(c));

        Assert.Equal(["session"], Strings(c, "SELECT kind FROM agent_tokens"));
        Exec(c, "INSERT INTO agent_tokens (project_id, agent, token_hash, created_at) VALUES ('p1', 'human', 'h2', 't')");
        Assert.Equal("session", Strings(c, "SELECT kind FROM agent_tokens WHERE token_hash = 'h2'").Single());
        Assert.Equal(
            ["project_id", "id", "task_id", "author", "body", "message_id", "created_at"],
            Strings(c, "SELECT name FROM pragma_table_info('task_comments')"));
        Assert.Contains("ix_task_comments_task", Strings(c, "SELECT name FROM sqlite_master WHERE type = 'index'"));
    }

    /// <summary>A new database with the migrations up to <paramref name="lastVersion"/>.</summary>
    private SqliteConnection OpenAsLeftBy(int lastVersion)
    {
        Directory.CreateDirectory(_dir.Path);
        var c = OpenRaw(_dir);
        Exec(c, "CREATE TABLE schema_migrations (version INTEGER NOT NULL PRIMARY KEY, applied_at TEXT NOT NULL)");
        foreach (var (version, sql) in MigrationRunner.Available.Where(m => m.Version <= lastVersion))
        {
            Exec(c, sql);
            Exec(c, $"INSERT INTO schema_migrations VALUES ({version}, '2026-11-01T00:00:00.0000000Z')");
        }
        return c;
    }

    [Fact]
    public void Migration_0009_adds_pull_requests_to_a_database_with_tasks()
    {
        using var c = OpenAsLeftBy(8);
        Exec(c, """
            INSERT INTO projects (id, name, board_provider, created_at) VALUES ('p1', 'shop', 'local', 't');
            INSERT INTO teams (project_id, name, created_at) VALUES ('p1', 'default', 't');
            INSERT INTO tasks (project_id, id, number, title, description, status, team, created_by, refs, version, created_at, updated_at, released_at)
                VALUES ('p1', 't1', 1, 'Login', '', 'done', 'default', 'human', '[]', 4, 't', 't', 'r');
            """);

        Assert.Equal(Latest - 8, MigrationRunner.Apply(c));

        Assert.Equal(["t1 done 4 r"], Strings(c, "SELECT id || ' ' || status || ' ' || version || ' ' || released_at FROM tasks"));
        Exec(c, """
            INSERT INTO pull_requests (project_id, id, url, state) VALUES ('p1', 'pr1', 'https://git.example.org/1', 'unchecked');
            INSERT INTO task_pull_requests VALUES ('p1', 't1', 'pr1', 'human', 't');
            """);
        Assert.Throws<SqliteException>(() =>
            Exec(c, "INSERT INTO pull_requests (project_id, id, url, state) VALUES ('p1', 'pr2', 'https://git.example.org/1', 'unchecked')"));
    }

    /// <summary>The older server is represented by the statement it runs (before migration 0010): keep it as it is.</summary>
    [Fact]
    public void Migration_0010_keeps_messages_and_an_older_server_still_adds_them()
    {
        const string olderInsert = """
            INSERT INTO messages (project_id, id, protocol_version, from_agent, to_raw, recipients, type, thread,
                reply_to, priority, body, refs, idempotency_key, created_at, expires_at)
            VALUES ('p1', $id, '2.1', 'human', '["dev-1"]', '["dev-1"]', 'info', 't', NULL, 'normal', 'b', '[]', NULL, 't', NULL)
            """;
        using var c = OpenAsLeftBy(9);
        Exec(c, "INSERT INTO projects (id, name, board_provider, created_at) VALUES ('p1', 'shop', 'local', 't')");
        Exec(c, olderInsert, ("$id", "m1"));

        Assert.Equal(Latest - 9, MigrationRunner.Apply(c));
        Exec(c, olderInsert, ("$id", "m2"));

        Assert.Equal(["m1 -", "m2 -"], Strings(c, "SELECT id || ' ' || COALESCE(in_place_of, '-') FROM messages ORDER BY id"));
    }

    [Fact]
    public void Runner_applies_pending_migrations_only_once()
    {
        Directory.CreateDirectory(_dir.Path);
        using var c = OpenRaw(_dir);

        Assert.Equal(Latest, MigrationRunner.Apply(c));
        Assert.Equal(0, MigrationRunner.Apply(c));
        Assert.Equal(AllVersions, Strings(c, "SELECT version FROM schema_migrations ORDER BY version"));
    }
}
