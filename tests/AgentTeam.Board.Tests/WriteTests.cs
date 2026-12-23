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
        await page.GetByTestId("directive-to").FillAsync("alice");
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
}
