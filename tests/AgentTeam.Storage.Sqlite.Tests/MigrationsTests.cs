using Microsoft.Data.Sqlite;

namespace AgentTeam.Storage.Sqlite.Tests;

public sealed class MigrationsTests : IDisposable
{
    private readonly TempDataDir _dir = new();

    // Domain tables from data-model.md: all of them must have project_id.
    private static readonly string[] DomainTables =
    [
        "teams", "agents", "messages", "receipts", "tasks", "task_dependencies", "task_history",
        "contracts", "contract_versions", "contract_subscriptions", "file_reservations", "events", "agent_tokens",
        "task_comments", "runner_log_lines", "runner_turns", "usage_attempts", "usage_sessions", "usage_policies", "usage_holds", "access_sessions", "invitations", "permissions",
    ];

    public void Dispose() => _dir.Dispose();

    private SqliteConnection OpenRaw()
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _dir.DatabasePath, Pooling = false }.ToString());
        c.Open();
        return c;
    }

    private static List<string> Strings(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        var list = new List<string>();
        while (r.Read())
        {
            list.Add(Convert.ToString(r.GetValue(0), System.Globalization.CultureInfo.InvariantCulture)!);
        }
        return list;
    }

    [Fact]
    public async Task First_start_creates_database_in_missing_data_dir_with_wal()
    {
        Assert.False(Directory.Exists(_dir.Path));
        await using (new SqliteTeamStore(_dir.Path))
        {
        }

        Assert.True(File.Exists(_dir.DatabasePath));
        using var c = OpenRaw();
        Assert.Equal("wal", Strings(c, "PRAGMA journal_mode").Single());
        Assert.Equal(["1", "2", "3", "4", "5", "6", "7", "8"], Strings(c, "SELECT version FROM schema_migrations ORDER BY version"));
    }

    [Fact]
    public async Task Schema_contains_all_domain_tables_with_project_id()
    {
        await using (new SqliteTeamStore(_dir.Path))
        {
        }

        using var c = OpenRaw();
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

        using var c = OpenRaw();
        Assert.Equal(["1", "2", "3", "4", "5", "6", "7", "8"], Strings(c, "SELECT version FROM schema_migrations ORDER BY version"));
    }

    /// <summary>007 T002: messages.expires_at, agent_tokens.expires_at, runner_log_lines and runner_turns; data of 0003 stays.</summary>
    [Fact]
    public void Migration_0004_upgrades_a_0003_database_keeping_its_data()
    {
        Directory.CreateDirectory(_dir.Path);
        using var c = OpenRaw();
        Exec(c, "CREATE TABLE schema_migrations (version INTEGER NOT NULL PRIMARY KEY, applied_at TEXT NOT NULL)");
        foreach (var (version, sql) in MigrationRunner.Available.Where(m => m.Version <= 3))
        {
            Exec(c, sql);
            Exec(c, $"INSERT INTO schema_migrations VALUES ({version}, '2026-11-01T00:00:00.0000000Z')");
        }
        Exec(c, """
            INSERT INTO projects (id, name, board_provider, created_at) VALUES ('p1', 'shop', 'local', 't');
            INSERT INTO teams (project_id, name, created_at) VALUES ('p1', 'default', 't');
            INSERT INTO agents (project_id, name, team, role, cli_kind, manual_status, token_hash, last_seen_at, joined_at)
                VALUES ('p1', 'human', 'default', 'human', 'human', 'idle', 'h1', 't', 't');
            INSERT INTO agent_tokens (project_id, agent, token_hash, created_at, kind) VALUES ('p1', 'human', 'h1', 't', 'board');
            INSERT INTO messages (project_id, id, protocol_version, from_agent, to_raw, recipients, type, thread, priority, body, refs, created_at)
                VALUES ('p1', 'm1', '1.1', 'human', '[]', '[]', 'question', 't', 'normal', 'b', '[]', 't');
            """);

        Assert.Equal(5, MigrationRunner.Apply(c));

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
        Directory.CreateDirectory(_dir.Path);
        using var c = OpenRaw();
        // A database as left by 001: migrations 1 and 2 applied, one agent with a token.
        Exec(c, "CREATE TABLE schema_migrations (version INTEGER NOT NULL PRIMARY KEY, applied_at TEXT NOT NULL)");
        foreach (var (version, sql) in MigrationRunner.Available.Where(m => m.Version <= 2))
        {
            Exec(c, sql);
            Exec(c, $"INSERT INTO schema_migrations VALUES ({version}, '2026-11-01T00:00:00.0000000Z')");
        }
        Exec(c, """
            INSERT INTO projects (id, name, board_provider, created_at) VALUES ('p1', 'shop', 'local', 't');
            INSERT INTO teams (project_id, name, created_at) VALUES ('p1', 'default', 't');
            INSERT INTO agents (project_id, name, team, role, cli_kind, manual_status, token_hash, last_seen_at, joined_at)
                VALUES ('p1', 'human', 'default', 'human', 'human', 'idle', 'h1', 't', 't');
            INSERT INTO agent_tokens (project_id, agent, token_hash, created_at) VALUES ('p1', 'human', 'h1', 't');
            """);

        Assert.Equal(6, MigrationRunner.Apply(c));

        Assert.Equal(["session"], Strings(c, "SELECT kind FROM agent_tokens"));
        Exec(c, "INSERT INTO agent_tokens (project_id, agent, token_hash, created_at) VALUES ('p1', 'human', 'h2', 't')");
        Assert.Equal("session", Strings(c, "SELECT kind FROM agent_tokens WHERE token_hash = 'h2'").Single());
        Assert.Equal(
            ["project_id", "id", "task_id", "author", "body", "message_id", "created_at"],
            Strings(c, "SELECT name FROM pragma_table_info('task_comments')"));
        Assert.Contains("ix_task_comments_task", Strings(c, "SELECT name FROM sqlite_master WHERE type = 'index'"));
    }

    private static void Exec(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    [Fact]
    public void Runner_applies_pending_migrations_only_once()
    {
        Directory.CreateDirectory(_dir.Path);
        using var c = OpenRaw();

        Assert.Equal(8, MigrationRunner.Apply(c));
        Assert.Equal(0, MigrationRunner.Apply(c));
        Assert.Equal(["1", "2", "3", "4", "5", "6", "7", "8"], Strings(c, "SELECT version FROM schema_migrations ORDER BY version"));
    }
}
