using static Microsoft.Playwright.Assertions;

namespace AgentTeam.Board.Tests;

/// <summary>The page starts up: token handling and the connection indicator (contracts/board-ui.md, research.md R2/R3).</summary>
public sealed class SmokeTests(BoardFixture board) : IClassFixture<BoardFixture>
{
    [Fact]
    public async Task Opening_the_access_url_goes_live_and_removes_the_token_from_the_address_bar()
    {
        var project = await board.SeedProjectAsync("smoke-shop");

        var page = await board.OpenBoardAsync(project);

        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
        await Expect(page.GetByTestId("project-name")).ToHaveTextAsync("smoke-shop");
        Assert.Equal(board.PageUrl(project.Id), page.Url);
        Assert.DoesNotContain(project.BoardToken, page.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reloading_the_page_keeps_working_with_the_token_from_session_storage()
    {
        var project = await board.SeedProjectAsync("reload-shop");
        var page = await board.OpenBoardAsync(project);
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");

        await page.ReloadAsync();

        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
        await Expect(page.GetByTestId("project-name")).ToHaveTextAsync("reload-shop");
    }

    [Fact]
    public async Task A_revoked_link_shows_unauthorized_with_how_to_get_a_new_one()
    {
        var project = await board.SeedProjectAsync("revoked-shop");
        using var human = board.Http(project.HumanToken);
        (await human.DeleteAsync($"/api/v1/projects/{project.Id}/board/access")).EnsureSuccessStatusCode();

        var page = await board.OpenBoardAsync(project);

        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("unauthorized");
        await Expect(page.GetByTestId("conn-message")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("conn-message")).ToContainTextAsync("team board --web");
        Assert.DoesNotContain(project.BoardToken, page.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_any_token_the_page_is_unauthorized()
    {
        var project = await board.SeedProjectAsync("no-token-shop");
        var page = await board.NewPageAsync();

        await page.GotoAsync(board.PageUrl(project.Id));

        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("unauthorized");
    }
}
