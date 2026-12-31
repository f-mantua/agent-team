using Microsoft.Data.Sqlite;

namespace AgentTeam.Storage.Sqlite.Tests;

public class UsageMigrationTests
{
    [Fact]
    public void Upgrade_from_four_preserves_data_and_scopes_attempts()
    {
        using var c = new SqliteConnection("Data Source=:memory:");
        c.Open();
        using var cmd = c.CreateCommand();
        void Run(string sql) { cmd.CommandText = sql; cmd.ExecuteNonQuery(); }
        Run("CREATE TABLE schema_migrations(version INTEGER PRIMARY KEY, applied_at TEXT)");
        foreach (var m in MigrationRunner.Available.Where(m => m.Version <= 4))
            Run(m.Sql + $"\nINSERT INTO schema_migrations VALUES ({m.Version}, 't');");
        Run("INSERT INTO projects(id,name,board_provider,created_at) VALUES ('p','test','local','t')");
        Assert.Equal(MigrationsTests.Latest - 4, MigrationRunner.Apply(c));
        Assert.Equal(0, MigrationRunner.Apply(c));
        cmd.CommandText = "SELECT name FROM projects";
        Assert.Equal("test", cmd.ExecuteScalar());
        const string insert = "INSERT INTO usage_attempts(project_id,agent,id,start_json) VALUES ";
        Run(insert + "('p','a','1','{}'),('q','a','1','{}')");
        Assert.Throws<SqliteException>(() => Run(insert + "('p','a','2','{}')"));
        Assert.Throws<SqliteException>(() => Run(insert + "('p','b','1','{}')"));
    }
}
