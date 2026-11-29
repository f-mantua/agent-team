using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests.Services;

/// <summary>Board link tokens (protocol §7): they identify the human, say they are board tokens and expire.</summary>
public class BoardTokenTests
{
    [Fact]
    public async Task A_board_token_resolves_to_the_human_as_a_board_caller()
    {
        var h = new CoreHarness();
        var init = await h.InitProjectAsync();
        var human = await h.Core.Agents.ResolveAsync(init.Project.Id, init.HumanToken);
        var access = await h.Core.WebBoard.CreateAccessAsync(human, "http://127.0.0.1:5199");

        var board = await h.Core.Agents.ResolveCallerAsync(init.Project.Id, access.Token);
        var session = await h.Core.Agents.ResolveCallerAsync(init.Project.Id, init.HumanToken);

        Assert.Equal(Names.HumanAgent, board.Agent.Name);
        Assert.Equal(TokenKind.Board, board.Kind);
        Assert.Equal(TokenKind.Session, session.Kind);
    }

    [Fact]
    public async Task A_board_token_expires_after_its_lifetime_and_session_tokens_do_not()
    {
        var h = new CoreHarness();
        var init = await h.InitProjectAsync();
        var human = await h.Core.Agents.ResolveAsync(init.Project.Id, init.HumanToken);
        var access = await h.Core.WebBoard.CreateAccessAsync(human, "http://127.0.0.1:5199");

        h.Time.Advance(AgentTeam.Core.Services.WebBoardService.LinkLifetime - TimeSpan.FromMinutes(1));
        await h.Core.Agents.ResolveCallerAsync(init.Project.Id, access.Token);
        h.Time.Advance(TimeSpan.FromMinutes(2));

        var error = await Assert.ThrowsAsync<TeamException>(() => h.Core.Agents.ResolveCallerAsync(init.Project.Id, access.Token));
        Assert.Equal(ErrorCodes.Unauthorized, error.Code);
        Assert.Contains("expired", error.Message);
        Assert.Contains("team board --web", error.Message);
        await h.Core.Agents.ResolveCallerAsync(init.Project.Id, init.HumanToken);
    }
}
