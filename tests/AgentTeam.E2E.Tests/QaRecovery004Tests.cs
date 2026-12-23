using System.Text.Json;
using AgentTeam.Cli;
using AgentTeam.Cli.Config;
using AgentTeam.Contracts;
using AgentTeam.Core.Services;
using AgentTeam.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace AgentTeam.E2E.Tests;

/// <summary>QA acceptance probes for the 004 upgrade and recovery steps (T-36 round 2).</summary>
public sealed class QaRecovery004Tests
{
    private static void Sql(E2EHarness h, params string[] statements)
    {
        using var c = new SqliteConnection($"Data Source={Path.Combine(h.DataDir, SqliteTeamStore.DatabaseFileName)};Foreign Keys=True;Pooling=False");
        c.Open();
        foreach (var sql in statements)
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
    }

    [Fact] // README "Upgrading existing projects": real migration 0005 database + pre-004 credentials.json
    public async Task A_0005_database_with_old_credentials_works_after_bind_and_reset()
    {
        const string id = "01M98EF09BVNVH3W61E2EAB0RK";
        await using var h = await E2EHarness.StartAsync();
        await h.StopServerAsync();
        SqliteConnection.ClearAllPools();
        foreach (var file in Directory.EnumerateFiles(h.DataDir)) File.Delete(file);
        var hash = new TokenService();
        var t = DateTimeOffset.UtcNow.AddDays(-3).ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", System.Globalization.CultureInfo.InvariantCulture);
        Sql(h, [
            "CREATE TABLE schema_migrations(version INTEGER PRIMARY KEY, applied_at TEXT)",
            .. MigrationRunner.Available.Where(m => m.Version <= 5).Select(m => m.Sql + $"\nINSERT INTO schema_migrations VALUES ({m.Version}, '{t}');"),
            $"INSERT INTO projects(id,name,board_provider,created_at) VALUES ('{id}','old','local','{t}')",
            $"INSERT INTO teams(project_id,name,created_at) VALUES ('{id}','default','{t}')",
            $"INSERT INTO agents VALUES ('{id}','human','default','human','human','idle','s1','{t}','{t}',NULL)",
            $"INSERT INTO agents VALUES ('{id}','alice','default','dev','claude','idle','s2','{t}','{t}',NULL)",
            $"INSERT INTO agent_tokens(project_id,agent,token_hash,created_at,kind) VALUES ('{id}','human','{hash.Hash("old-human")}','{t}','session')",
            $"INSERT INTO agent_tokens(project_id,agent,token_hash,created_at,kind) VALUES ('{id}','alice','{hash.Hash("old-alice")}','{t}','session')",
        ]);
        var dir = h.NewProjectDir("old");
        new ProjectConfig { ProjectId = id, Name = "old", Server = h.ServerUrl }.Save(dir);
        var store = new CredentialStore(Path.Combine(h.Home, ".agent-team"));
        File.WriteAllText(store.FilePath, JsonSerializer.Serialize(new Dictionary<string, Dictionary<string, string>>
        {
            [id] = new() { ["human"] = "old-human", ["alice"] = "old-alice" },
        }));
        await h.StartServerAsync();

        Assert.NotEqual(0, (await h.TeamAsync(dir, "status")).ExitCode);
        var bind = await h.TeamAsync(dir, "admin", "bind-credentials", "--server", h.ServerUrl);
        Assert.True(bind.ExitCode == 0, bind.Error);
        string[][] commands = [["status"], ["renew"], ["--as", "alice", "members"], ["--as", "alice", "renew"], ["invite", "bob", "--role", "dev"]];
        foreach (var command in commands)
        {
            var run = await h.TeamAsync(dir, command);
            Assert.True(run.ExitCode == 0, string.Join(' ', command) + ": " + run.Error);
        }

        await h.StopServerAsync();
        var reset = await h.TeamAsync(dir, "admin", "reset-human", "--data-dir", h.DataDir, "--server", h.ServerUrl);
        Assert.True(reset.ExitCode == 0, reset.Error);
        await h.StartServerAsync();
        Assert.Equal(0, (await h.TeamAsync(dir, "status")).ExitCode);
        Assert.Equal(0, (await h.TeamAsync(dir, "--as", "alice", "members")).ExitCode);
    }

    [Fact] // SECURITY.md "Admission and recovery": everything expired, not just revoked
    public async Task An_expired_human_recovers_and_can_re_enroll_an_expired_agent()
    {
        await using var h = await E2EHarness.StartAsync();
        var dir = h.NewProjectDir("expired");
        await h.InitProjectAsync(dir, "expired", ("alice", "dev"));
        await h.StopServerAsync();
        Sql(h, "UPDATE agent_tokens SET expires_at='2020-01-01T00:00:00.0000000Z'");
        await h.StartServerAsync();
        Assert.NotEqual(0, (await h.TeamAsync(dir, "status")).ExitCode);
        Assert.NotEqual(0, (await h.TeamAsync(dir, "renew")).ExitCode);
        await h.StopServerAsync();

        var reset = await h.TeamAsync(dir, "admin", "reset-human", "--data-dir", h.DataDir, "--server", h.ServerUrl);
        Assert.True(reset.ExitCode == 0, reset.Error);

        await h.StartServerAsync();
        var status = await h.TeamAsync(dir, "status");
        Assert.True(status.ExitCode == 0, status.Error);
        Assert.DoesNotContain("warning", status.Error, StringComparison.Ordinal);
        Assert.NotEqual(0, (await h.TeamAsync(dir, "--as", "alice", "members")).ExitCode);
        var invite = await h.TeamAsync(dir, "invite", "alice", "--role", "dev");
        Assert.True(invite.ExitCode == 0, invite.Error);
        var error = new StringWriter();
        var joined = await CliApp.RunAsync(["join", "alice", "--role", "dev", "--invite-stdin"],
            h.Env(dir) with { In = new StringReader(invite.Out), Error = error });
        Assert.True(joined == 0, error.ToString());
        Assert.Equal(0, (await h.TeamAsync(dir, "--as", "alice", "members")).ExitCode);
    }
}
