using Microsoft.Data.Sqlite;
namespace AgentTeam.Storage.Sqlite.Tests;
public class ReviewUpgradeTests
{
    [Fact]
    public async Task Legacy_board_grant_has_readable_expiry()
    {
        var dir = Directory.CreateTempSubdirectory("review-upgrade-").FullName;
        using (var c = new SqliteConnection("Data Source="+Path.Combine(dir,"team.db")+";Foreign Keys=True;Pooling=False"))
        {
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
                  ('p','human','a','2026-12-23T12:00:00.0000000Z','session',NULL),
                  ('p','human','b','2026-12-23T12:00:00.0000000Z','board',NULL);
                """);
        }
        using var store = new SqliteTeamStore(dir);
        var sessions = await store.ReadAsync(s=>s.Sessions.ListSessionsAsync("p"));
        Assert.Equal(DateTimeOffset.Parse("2026-12-24T12:00:00Z"),Assert.Single(sessions,s=>s.Scope=="board").ExpiresAt);
    }
}
