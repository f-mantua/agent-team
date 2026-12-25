namespace AgentTeam.Distribution.Tests;

public sealed class ComposeTests
{
    [Fact]
    public void Only_compose_opts_into_wildcard_TLS_and_only_publishes_to_loopback()
    {
        var compose = File.ReadAllText(Path.Combine(Repo.Root, "compose.yaml"));
        var image = File.ReadAllText(Path.Combine(Repo.Root, "Dockerfile"));
        Assert.Contains("127.0.0.1:${AGENT_TEAM_PORT:-5199}:5199",compose);
        Assert.Contains("--local-compose",compose);
        Assert.Contains("--network",compose);
        Assert.Contains("https://127.0.0.1:${AGENT_TEAM_PORT:-5199}",compose);
        Assert.DoesNotContain("0.0.0.0",image);
        Assert.DoesNotContain("admin.token",compose);
    }
}
