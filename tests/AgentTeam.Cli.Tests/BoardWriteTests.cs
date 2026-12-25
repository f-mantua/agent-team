using AgentTeam.Contracts;
namespace AgentTeam.Cli.Tests;

public sealed class BoardWriteTests
{
    [Fact]
    public async Task Only_human_can_request_explicit_write_without_answer()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("alice");
        Assert.NotEqual(0, (await h.RunAsync("--as", "alice", "board", "--web", "--write", "--no-open")).ExitCode);
        var result = await h.RunAsync("board", "--web", "--write", "--no-open", "--json");
        Assert.Equal(0, result.ExitCode);
        var grant = result.Json<BoardAccessDto>();
        Assert.NotNull(grant.WriteToken);
        Assert.Contains("&write=" + grant.WriteToken, grant.Url);
        Assert.Null(grant.AnswerToken);
    }
}
