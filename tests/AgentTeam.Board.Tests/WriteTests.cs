using AgentTeam.Contracts;
using static Microsoft.Playwright.Assertions;
namespace AgentTeam.Board.Tests;

public sealed class WriteTests(BoardFixture board) : IClassFixture<BoardFixture>
{
    [Fact]
    public async Task Writer_can_create_and_preview_directives_then_downgrade()
    {
        var p = await board.SeedProjectAsync("write", write: true);
        var seed = new ProjectSeed(board, p);
        var alice = await seed.JoinAsync("alice");
        var page = await board.OpenBoardAsync(p);
        await page.GetByTestId("new-title").FillAsync("Mobile task", new() { Timeout = 3000 });
        await page.GetByTestId("new-submit").ClickAsync();
        await Expect(page.GetByTestId("card-T-1")).ToContainTextAsync("Mobile task");
        await page.GetByTestId("directive-to").Locator("summary").ClickAsync();
        await page.GetByTestId("to-alice@default").CheckAsync();
        await page.GetByTestId("directive-body").FillAsync("<b>plain text</b>");
        await page.GetByTestId("preview").ClickAsync();
        await Expect(page.GetByTestId("confirm")).ToContainTextAsync("<b>plain text</b>");
        await page.GetByTestId("cancel").ClickAsync();
        await Expect(page.GetByTestId("confirm")).ToBeHiddenAsync();
        Assert.Empty(await seed.InboxAsync(alice));
        await page.GetByTestId("preview").ClickAsync();
        await page.GetByTestId("send").ClickAsync();
        await Expect(page.GetByTestId("confirm")).ToBeHiddenAsync();
        var directive = Assert.Single(await seed.InboxAsync(alice));
        Assert.Equal(MessageType.Directive, directive.Type);
        Assert.Equal(Priority.Urgent, directive.Priority);
        await page.GetByTestId("card-T-1").ClickAsync();
        await page.GetByTestId("assign-name").FillAsync("alice");
        await page.GetByTestId("assign").ClickAsync();
        await Expect(page.GetByTestId("detail-assignee")).ToContainTextAsync("alice");
        await page.GetByTestId("move-state").SelectOptionAsync("doing");
        await page.GetByTestId("move").ClickAsync();
        await Expect(page.GetByTestId("detail-status")).ToHaveTextAsync("doing");
        await page.GotoAsync(p.AccessUrl.Split('&')[0]);
        await Expect(page.GetByTestId("new-title")).ToBeHiddenAsync();
    }

    [Fact]
    public async Task Ten_double_submits_create_ten_tasks_and_a_second_viewer_sees_each()
    {
        var p = await board.SeedProjectAsync("pair", write: true);
        var first = await board.OpenBoardAsync(p);
        var other = await board.OpenBoardAsync(p);
        var submit = first.GetByTestId("new-submit");
        for (var i = 1; i <= 10; i++)
        {
            await first.GetByTestId("new-title").FillAsync($"Title {i}");
            await submit.EvaluateAsync("button => { button.click(); button.click(); }");
            await Expect(other.GetByTestId($"card-T-{i}")).ToContainTextAsync($"Title {i}", new() { Timeout = 2000 });
            await Expect(submit).ToBeEnabledAsync();
        }
        await Expect(other.Locator("[data-testid^='card-T-']")).ToHaveCountAsync(10);
    }

    [Fact]
    public async Task Stale_assignment_refreshes_the_winner_without_replaying()
    {
        var p = await board.SeedProjectAsync("stale", write: true);
        var seed = new ProjectSeed(board, p);
        var alice = await seed.JoinAsync("alice");
        await seed.JoinAsync("bob");
        var task = await seed.CreateTaskAsync("Race");
        var page = await board.OpenBoardAsync(p);
        var attempts = 0;
        await page.RouteAsync("**/assign", async route =>
        {
            if (++attempts == 1) await seed.ClaimAsync(alice, task.Id);
            await route.ContinueAsync();
        });
        await page.GetByTestId("card-T-1").ClickAsync();
        await Expect(page.GetByTestId("detail-status")).ToHaveTextAsync("todo");
        await page.GetByTestId("assign-name").FillAsync("bob");
        await page.GetByTestId("assign").ClickAsync();
        await Expect(page.GetByTestId("comment-error")).ToContainTextAsync("Task changed");
        await Expect(page.GetByTestId("detail-assignee")).ToContainTextAsync("alice");
        Assert.Equal(1, attempts);
    }
}
