using Microsoft.Data.Sqlite;

namespace AgentTeam.Storage.Sqlite.Tests;

public sealed class MigrationsTests : IDisposable
{
    private readonly TempDataDir _dir = new();

    // Tabelle di dominio di data-model.md: tutte devono avere project_id.
    private static readonly string[] DomainTables =
    [
        "teams", "agents", "messages", "receipts", "tasks", "task_dependencies", "task_history",
        "contracts", "contract_versions", "contract_subscriptions", "file_reservations", "events", "agent_tokens",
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
        Assert.Equal(["1", "2"], Strings(c, "SELECT version FROM schema_migrations ORDER BY version"));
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
        // Nessuna tabella di dominio dimenticata nell'elenco.
        Assert.Empty(tables.Except(DomainTables).Except(["projects", "schema_migrations"]));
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
        Assert.Equal(["1", "2"], Strings(c, "SELECT version FROM schema_migrations ORDER BY version"));
    }

    [Fact]
    public void Runner_applies_pending_migrations_only_once()
    {
        Directory.CreateDirectory(_dir.Path);
        using var c = OpenRaw();

        Assert.Equal(2, MigrationRunner.Apply(c));
        Assert.Equal(0, MigrationRunner.Apply(c));
        Assert.Equal(["1", "2"], Strings(c, "SELECT version FROM schema_migrations ORDER BY version"));
    }
}
