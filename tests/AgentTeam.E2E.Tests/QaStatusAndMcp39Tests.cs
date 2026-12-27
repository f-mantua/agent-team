using System.Globalization;
using System.Text.Json.Nodes;
using AgentTeam.Cli.Config;
using AgentTeam.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace AgentTeam.E2E.Tests;

/// <summary>QA probes for T-39 c (expiry warning), e (.mcp.json fields) and f (each worktree).</summary>
public sealed class QaStatusAndMcp39Tests
{
    private static string At(double days) =>
        DateTimeOffset.UtcNow.AddDays(days).ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);

    [Theory] // The project's own session lives 30 days; two more are added.
    [InlineData(-1, 3, true)]
    [InlineData(-1, 20, false)]
    [InlineData(-1, -2, false)]
    [InlineData(3, 20, true)]
    public async Task Status_ignores_expired_sessions_but_not_live_ones(double first, double second, bool warns)
    {
        await using var h = await E2EHarness.StartAsync();
        var dir = h.NewProjectDir("expiry");
        var id = await h.InitProjectAsync(dir, "expiry");
        using (var c = new SqliteConnection($"Data Source={Path.Combine(h.DataDir, SqliteTeamStore.DatabaseFileName)};Pooling=False"))
        {
            c.Open();
            foreach (var days in new[] { first, second })
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = """
                    INSERT INTO access_sessions(id,project_id,agent,scope) VALUES ($h,$p,'human','human');
                    INSERT INTO agent_tokens(project_id,agent,token_hash,created_at,kind,expires_at,session_id) VALUES ($p,'human',$h,$c,'session',$e,$h);
                    """;
                cmd.Parameters.AddWithValue("$p", id);
                cmd.Parameters.AddWithValue("$h", "qa" + Guid.NewGuid().ToString("N"));
                cmd.Parameters.AddWithValue("$c", At(-10));
                cmd.Parameters.AddWithValue("$e", At(days));
                cmd.ExecuteNonQuery();
            }
        }
        // The server lists all three, so an ignored one was ignored by the command.
        Assert.Equal(3, (await h.TeamAsync(dir, "sessions", "--json")).Json<AgentTeam.Contracts.SessionDto[]>().Count(s => s.Scope == "human"));
        var status = await h.TeamAsync(dir, "status");
        Assert.True(status.ExitCode == 0, status.Error);
        Assert.True(warns == status.Error.Contains("team renew", StringComparison.Ordinal), status.Error);
    }

    [Theory]
    [InlineData("""{"type":"http","url":"http://old","headers":{"X-Test":"keep"},"timeout":45}""")]
    [InlineData("null")]
    [InlineData("\"text\"")]
    [InlineData("[]")]
    public async Task Bind_again_in_a_second_worktree_keeps_the_extra_mcp_fields(string entry)
    {
        await using var h = await E2EHarness.StartAsync();
        var dir = h.NewProjectDir("main");
        var id = await h.InitProjectAsync(dir, "main");
        var worktree = h.NewProjectDir("worktree");
        (ProjectConfig.Find(dir)!.Value.Config with { Server = "http://127.0.0.1:1" }).Save(worktree);
        var path = Path.Combine(worktree, ".mcp.json");
        File.WriteAllText(path, $$$"""{"mcpServers":{"agent-team":{{{entry}}},"github":{"command":"gh"}},"other":42}""");

        var bind = await h.TeamAsync(worktree, "admin", "bind-credentials", "--server", h.ServerUrl);

        Assert.True(bind.ExitCode == 0, bind.Error);
        var mcp = JsonNode.Parse(File.ReadAllText(path))!;
        var ours = mcp["mcpServers"]!["agent-team"]!;
        Assert.Equal($"{h.ServerUrl}/mcp/{id}", (string?)ours["url"]);
        Assert.Equal("http", (string?)ours["type"]);
        Assert.Equal("gh", (string?)mcp["mcpServers"]!["github"]!["command"]);
        Assert.Equal(42, (int)mcp["other"]!);
        if (entry.StartsWith('{'))
        {
            Assert.Equal("keep", (string?)ours["headers"]!["X-Test"]);
            Assert.Equal(45, (int)ours["timeout"]!);
        }
        Assert.Equal(h.ServerUrl, ProjectConfig.Find(worktree)!.Value.Config.Server);
        Assert.Equal(0, (await h.TeamAsync(worktree, "status")).ExitCode);
    }
}
