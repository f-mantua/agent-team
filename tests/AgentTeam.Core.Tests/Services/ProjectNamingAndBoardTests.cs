using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests.Services;

public class ProjectNamingAndBoardTests
{
    [Fact]
    public async Task Duplicate_name_case_insensitive_conflicts_with_suggestion()
    {
        var h = new CoreHarness();
        await h.InitProjectAsync("shop");
        await h.InitProjectAsync("shop-2");

        var ex = await Assert.ThrowsAsync<TeamException>(() => h.Core.Projects.InitAsync(new InitProjectRequest { Name = "SHOP" }));

        Assert.Equal(ErrorCodes.ProjectNameConflict, ex.Code);
        Assert.Equal("shop-3", ex.Details!["suggestion"]!.GetValue<string>());
    }

    [Fact]
    public async Task Init_stores_board_config_and_board_is_resolved_from_provider()
    {
        var h = new CoreHarness();
        var res = await h.Core.Projects.InitAsync(new InitProjectRequest { Name = "shop", Board = new BoardConfigDto { Provider = BoardProvider.Local } });

        Assert.Equal(BoardProvider.Local, res.Project.Board.Provider);
        var board = await h.Core.Boards.ForProjectAsync(res.Project.Id);
        Assert.Equal(BoardProvider.Local, board.Provider);
    }

    [Fact]
    public async Task Update_board_keeps_settings_and_rejects_unavailable_providers()
    {
        var h = new CoreHarness();
        var res = await h.InitProjectAsync("shop");
        var human = await h.Core.Agents.ResolveAsync(res.Project.Id, res.HumanToken);

        var updated = await h.Core.Projects.UpdateBoardAsync(human,
            new BoardConfigDto { Provider = BoardProvider.Local, Settings = new() { ["columns"] = "todo,doing,done" } });
        Assert.Equal("todo,doing,done", updated.Board.Settings!["columns"]);
        Assert.Equal("todo,doing,done", (await h.Core.Projects.GetAsync(res.Project.Id)).Board.Settings!["columns"]);

        var ex = await Assert.ThrowsAsync<TeamException>(() => h.Core.Projects.UpdateBoardAsync(human, new BoardConfigDto { Provider = BoardProvider.Github }));
        Assert.Equal(ErrorCodes.ValidationError, ex.Code);
        var init = await Assert.ThrowsAsync<TeamException>(() => h.Core.Projects.InitAsync(new InitProjectRequest { Name = "gh", Board = new BoardConfigDto { Provider = BoardProvider.Github } }));
        Assert.Equal(ErrorCodes.ValidationError, init.Code);
    }

    [Fact]
    public async Task Only_human_or_lead_can_change_the_board()
    {
        var t = await Team1.CreateAsync(("dev-1", "dev", "default"));
        var ex = await Assert.ThrowsAsync<TeamException>(() => t.Core.Projects.UpdateBoardAsync(t["dev-1"], new BoardConfigDto()));
        Assert.Equal(ErrorCodes.Unauthorized, ex.Code);
    }
}
