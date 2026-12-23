using System.Globalization;
using AgentTeam.Cli.Config;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests;

/// <summary>`team health` (specs/003 contracts/cli.md): no token, no project needed.</summary>
public class HealthCommandTests
{
    private sealed class OldServer : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
    }

    [Fact]
    public async Task Review004_missing_v2_health_reports_older_server()
    {
        using var dirs = new TempDirs();
        using var old = new OldServer();
        var result = await Cli.RunAsync(Cli.Offline(dirs) with { HttpHandler = old }, ["health"]);
        Assert.Equal(20,result.ExitCode);
        Assert.Contains("older",result.Error);
    }

    [Fact]
    public async Task Health_reports_the_server_with_its_version_and_url()
    {
        await using var h = await CliHarness.StartAsync();

        var res = await h.RunInAsync(h.Dirs.Root, "health", "--server", "http://127.0.0.1:5199");

        Assert.Equal(0, res.ExitCode);
        Assert.Equal($"ok · server {BuildInfo.Version} · protocol {Protocol.Version} · http://127.0.0.1:5199", res.Out.Trim());
    }

    [Fact]
    public async Task Health_as_json_returns_the_health_dto()
    {
        await using var h = await CliHarness.StartAsync();

        var health = (await h.RunInAsync(h.Dirs.Root, "health", "--json")).Json<HealthDto>();

        Assert.Equal("ok", health.Status);
        Assert.Equal(BuildInfo.Version, health.Version);
    }

    [Fact]
    public async Task No_server_is_server_unreachable_with_how_to_start_one()
    {
        using var dirs = new TempDirs();
        var url = $"http://127.0.0.1:{WaitCommandTests.ClosedPort().ToString(CultureInfo.InvariantCulture)}";

        var res = await Cli.RunAsync(Cli.Offline(dirs), ["health", "--server", url]);

        Assert.Equal(20, res.ExitCode);
        Assert.StartsWith("error[server_unreachable]", res.Error);
        Assert.Contains(url, res.Error);
        Assert.Contains("docker compose up -d", res.Error);
        Assert.Contains("never inside an agent session", res.Error);
    }

    [Fact]
    public async Task Health_uses_the_server_of_the_project_config()
    {
        using var dirs = new TempDirs();
        var url = $"http://127.0.0.1:{WaitCommandTests.ClosedPort().ToString(CultureInfo.InvariantCulture)}";
        new ProjectConfig { ProjectId = "01PID", Name = "shop", Server = url }.Save(dirs.Project);

        var res = await Cli.RunAsync(Cli.Offline(dirs), ["health"]);

        Assert.Equal(20, res.ExitCode);
        Assert.Contains(url, res.Error);
    }

    [Fact]
    public async Task Health_without_config_defaults_to_the_local_server()
    {
        using var dirs = new TempDirs();

        var res = await Cli.RunAsync(Cli.Offline(dirs, cwd: dirs.Root), ["health", "--json"]);

        // Either a developer's server answers on 5199 or not: the URL is the default one in both cases.
        Assert.True(res.ExitCode is 0 or 20, res.Error);
        if (res.ExitCode == 20)
        {
            Assert.Contains("http://127.0.0.1:5199", res.Out);
        }
    }
}
