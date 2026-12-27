using System.Net;
using System.Text.Json;
using AgentTeam.Cli.Config;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests;

/// <summary>
/// T-36 #20: credentials.json written before 004 is { projectId: { agent: token } } with no origin. Only the human binds it,
/// to a server they name (`team admin bind-credentials --server`); contracts/network.md "Origin and client cutover".
/// </summary>
public sealed class LegacyCredentialTests
{
    private const string Http = "http://127.0.0.1:5199";
    private const string Https = "https://127.0.0.1:5199";

    private static async Task<(CliHarness H, string Project)> UpgradedAsync()
    {
        var h = await CliHarness.StartAsync();
        var id = await h.SetupProjectAsync();
        await h.JoinAsync("dev-1");
        new KnownProjects(h.Dirs.DataDir).Upsert(ProjectConfig.Find(h.Dirs.Project)!.Value.Config, h.Dirs.Project);
        var store = new CredentialStore(h.Dirs.DataDir);
        WriteOld(h, new()
        {
            [id] = new() { ["human"] = store.Get(id, "human", Http)!, ["dev-1"] = store.Get(id, "dev-1", Http)! },
            ["other"] = new() { ["human"] = "other-token" },
        });
        return (h, id);
    }

    private static void WriteOld(CliHarness h, Dictionary<string, Dictionary<string, string>> content) =>
        File.WriteAllText(CredentialsPath(h), JsonSerializer.Serialize(content));

    private static string CredentialsPath(CliHarness h) => Path.Combine(h.Dirs.DataDir, "credentials.json");

    [Fact]
    public async Task An_old_file_works_again_once_the_human_binds_it()
    {
        var (h, id) = await UpgradedAsync();
        await using var _ = h;
        var old = new CredentialStore(h.Dirs.DataDir);
        var human = old.Get(id, "human")!;

        var before = await h.RunAsync("members");
        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.Unauthorized), before.ExitCode);
        Assert.Contains("team admin bind-credentials --server", before.Error, StringComparison.Ordinal);

        var bound = await h.RunAsync("admin", "bind-credentials", "--server", Http);

        Assert.True(bound.ExitCode == 0, bound.Error);
        Assert.DoesNotContain(human, bound.Out + bound.Error, StringComparison.Ordinal);
        string[][] commands = [["members"], ["--as", "dev-1", "members"], ["invite", "dev-2", "--role", "dev"], ["renew"], ["--project", id, "members"]];
        foreach (var command in commands)
        {
            var res = await h.RunAsync(command);
            Assert.True(res.ExitCode == 0, string.Join(' ', command) + ": " + res.Error);
        }
        // Only the named project was confirmed.
        Assert.Null(old.Get("other", "human", Http));
        Assert.Equal("other-token", old.Get("other", "human"));
        // Again: nothing left to bind, no harm.
        Assert.Equal(0, (await h.RunAsync("admin", "bind-credentials", "--server", Http)).ExitCode);
        Assert.Equal(0, (await h.RunAsync("members")).ExitCode);
    }

    [Fact]
    public async Task Compose_moves_the_project_from_http_to_https()
    {
        var (h, id) = await UpgradedAsync();
        await using var _ = h;
        var token = new CredentialStore(h.Dirs.DataDir).Get(id, "human");

        var path = Path.Combine(h.Dirs.Project, ".mcp.json");
        File.WriteAllText(path, """{"mcpServers":{"agent-team":{"timeout":45}}}""");
        var bound = await h.RunAsync("admin", "bind-credentials", "--server", Https);

        Assert.True(bound.ExitCode == 0, bound.Error);
        var store = new CredentialStore(h.Dirs.DataDir);
        Assert.Equal(token, store.Get(id, "human", Https));
        Assert.Null(store.Get(id, "human", Http));
        Assert.Equal(Https, ProjectConfig.Find(h.Dirs.Project)!.Value.Config.Server);
        Assert.Contains($"{Https}/mcp/{id}", File.ReadAllText(Path.Combine(h.Dirs.Project, ".mcp.json")), StringComparison.Ordinal);
        using var mcp = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(45, mcp.RootElement.GetProperty("mcpServers").GetProperty("agent-team").GetProperty("timeout").GetInt32());
        Assert.Equal(Https, Assert.Single(new KnownProjects(h.Dirs.DataDir).List(), p => p.ProjectId == id).Server);
        // No --server and no AGENT_TEAM_SERVER: the project folder now names the new origin.
        Assert.Equal(0, (await h.RunAsync("members")).ExitCode);
        Assert.Equal(0, (await h.RunAsync("--as", "dev-1", "members")).ExitCode);
        Assert.NotEqual(0, (await h.RunAsync("--server", Http, "members")).ExitCode);
    }

    [Fact]
    public async Task Agents_and_implicit_origins_cannot_bind()
    {
        var (h, _) = await UpgradedAsync();
        await using var __ = h;
        var before = File.ReadAllText(CredentialsPath(h));

        h.Variables[CliEnvironment.ServerVariable] = Http;
        Assert.NotEqual(0, (await h.RunAsync("admin", "bind-credentials")).ExitCode);
        h.Variables.Remove(CliEnvironment.ServerVariable);
        Assert.NotEqual(0, (await h.RunAsync("admin", "bind-credentials")).ExitCode);
        Assert.NotEqual(0, (await h.RunAsync("--as", "dev-1", "admin", "bind-credentials", "--server", Http)).ExitCode);
        Assert.NotEqual(0, (await h.RunAsync("admin", "bind-credentials", "--server", "http://remote.invalid")).ExitCode);
        foreach (var variable in new[] { "TEAM_AGENT", "AGENT_TEAM_RUNNER" })
        {
            h.Variables[variable] = "dev-1";
            var res = await h.RunAsync("admin", "bind-credentials", "--server", Http);
            Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), res.ExitCode);
            Assert.Contains("refused inside an agent session", res.Error, StringComparison.Ordinal);
            h.Variables.Remove(variable);
        }

        Assert.Equal(before, File.ReadAllText(CredentialsPath(h)));
    }

    private sealed class LaterClock(TimeSpan ahead) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + ahead;
    }

    [Theory] // T-36 #21: an expired human credential needs an offline reset, so status warns before that.
    [InlineData(20, false)]
    [InlineData(25, true)]
    [InlineData(31, false)]
    public async Task Status_warns_the_human_in_the_last_week_of_the_credential(int days, bool warns)
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();

        var res = await Cli.RunAsync(h.Environment() with { Time = new LaterClock(TimeSpan.FromDays(days)) }, ["status", "--json"]);

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Equal(warns, res.Error.Contains("team renew", StringComparison.Ordinal));
        Assert.DoesNotContain("team renew", res.Out, StringComparison.Ordinal);
    }

    private sealed class OtherServer : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
    }

    [Fact]
    public async Task A_server_that_does_not_know_the_human_leaves_everything_unbound()
    {
        var (h, _) = await UpgradedAsync();
        await using var __ = h;
        var before = File.ReadAllText(CredentialsPath(h));
        using var other = new OtherServer();

        var res = await Cli.RunAsync(h.Environment() with { HttpHandler = other }, ["admin", "bind-credentials", "--server", "http://127.0.0.1:5200"]);

        Assert.NotEqual(0, res.ExitCode);
        Assert.Equal(before, File.ReadAllText(CredentialsPath(h)));
        Assert.Equal(Http, ProjectConfig.Find(h.Dirs.Project)!.Value.Config.Server);
    }
}
