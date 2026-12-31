using Microsoft.Data.Sqlite;

namespace AgentTeam.Storage.Sqlite.Tests;

public sealed class NetworkMigrationTests
{
    [Fact]
    public void Upgrade_from_009_preserves_shorter_expiry_and_separates_legacy_devices()
    {
        using var c = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        c.Open();
        using var cmd = c.CreateCommand();
        void Run(string sql) { cmd.CommandText = sql; cmd.ExecuteNonQuery(); }
        Run("CREATE TABLE schema_migrations(version INTEGER PRIMARY KEY, applied_at TEXT)");
        foreach (var m in MigrationRunner.Available.Where(m => m.Version <= 5))
            Run(m.Sql + $"\nINSERT INTO schema_migrations VALUES ({m.Version}, 't');");
        Run("""
            INSERT INTO projects(id,name,board_provider,created_at) VALUES ('p','shop','local','t');
            INSERT INTO teams(project_id,name,created_at) VALUES ('p','default','t');
            INSERT INTO agents VALUES ('p','human','default','human','human','idle','a','t','t',NULL);
            INSERT INTO agent_tokens(project_id,agent,token_hash,created_at,kind,expires_at) VALUES
              ('p','human','a','t','session',NULL),
              ('p','human','b','t','session','2020-01-01T00:00:00.0000000Z'),
              ('p','human','c','t','answer','2021-01-01T00:00:00.0000000Z');
            """);
        Assert.Equal(MigrationsTests.Latest - 5, MigrationRunner.Apply(c));
        Assert.Equal(0, MigrationRunner.Apply(c));
        cmd.CommandText = "SELECT count(DISTINCT session_id) FROM agent_tokens WHERE expires_at IS NOT NULL";
        Assert.Equal(3L, cmd.ExecuteScalar());
        cmd.CommandText = "SELECT count(*) FROM agent_tokens WHERE expires_at LIKE '202_-01-01%' AND token_hash IN ('b','c')";
        Assert.Equal(2L, cmd.ExecuteScalar());
        cmd.CommandText = "SELECT julianday(expires_at)-julianday('now') FROM agent_tokens WHERE token_hash='a'";
        Assert.InRange((double)cmd.ExecuteScalar()!, 29.99, 30.01);
    }
}
