using static Microsoft.Playwright.Assertions;

namespace AgentTeam.Board.Tests;

public sealed class PhoneTests(BoardFixture board) : IClassFixture<BoardFixture>
{
    [Theory]
    [InlineData(360)]
    [InlineData(390)]
    public async Task Portrait_navigation_fits_and_has_touch_targets(int width)
    {
        var p = await board.SeedProjectAsync(new string('x', 55) + width);
        var seed = new ProjectSeed(board,p);
        await seed.CreateTeamAsync("team-with-quite-a-long-name-0123456789");
        await seed.JoinAsync("alice");
        await seed.CreateTaskAsync(new string('y',100));
        var page = await board.NewPageAsync();
        await page.SetViewportSizeAsync(width,800);
        await page.GotoAsync(p.AccessUrl);
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
        foreach (var name in new[] {"overview","kanban","questions","feed","agents","agent"})
        {
            var target = page.GetByTestId(name == "agent" ? "agent-row-alice" : "nav-" + name);

            Assert.True((await target.BoundingBoxAsync())?.Height >= 44 || name == "agent");
            await target.ClickAsync();
            Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"),name);
        }
    }
}
