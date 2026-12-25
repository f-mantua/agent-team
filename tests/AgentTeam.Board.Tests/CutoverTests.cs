using System.Net.Http.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace AgentTeam.Board.Tests;

public sealed class CutoverTests(BoardFixture board) : IClassFixture<BoardFixture>
{
    [Fact]
    public async Task Board_load_and_switch_use_v2_and_read_links_cannot_comment()
    {
        var a = await board.SeedProjectAsync("alpha");
        var b = await board.SeedProjectAsync("beta");
        var task = await new ProjectSeed(board,b).CreateTaskAsync("Read only");
        var page = await board.NewPageAsync();
        await page.RouteAsync("**/api/v1/**", route => route.AbortAsync());
        await page.GotoAsync(a.AccessUrl + $"&p={b.Id}.{b.BoardToken}");
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
        await page.GetByTestId("project-switcher").SelectOptionAsync(new SelectOptionValue { Label = "beta" });
        await page.GetByTestId($"card-{task.Number}").ClickAsync();
        await Expect(page.GetByTestId("task-detail")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("comment-input")).ToBeHiddenAsync();
        using var read = board.Http(b.BoardToken);
        var url = $"/api/v2/projects/{b.Id}/tasks/{task.Number}/comments";
        Assert.True((await read.GetAsync(url)).IsSuccessStatusCode);
        Assert.False((await read.PostAsJsonAsync(url, new { body = "denied" })).IsSuccessStatusCode);
    }
}
