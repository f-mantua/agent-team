using AgentTeam.Contracts;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace AgentTeam.Board.Tests;

/// <summary>QA probes for T-40 round 2: the delivery warning and the limit of 50 addresses.</summary>
public sealed class QaRecipients40Round2Tests(BoardFixture board) : IClassFixture<BoardFixture>
{
    private static ILocator Option(IPage page, string address) => page.GetByTestId("to-" + address);
    private static ILocator Notice(IPage page) => page.Locator("#writer output");
    private static Task OpenAsync(IPage page) => page.GetByTestId("directive-to").Locator("summary").ClickAsync();

    [Fact]
    public async Task A_recipient_that_leaves_while_the_send_is_pending_keeps_the_warning_too()
    {
        var p = await board.SeedProjectAsync("pending", write: true);
        var seed = new ProjectSeed(board, p);
        await seed.JoinAsync("alice");
        var bob = await seed.JoinAsync("bob");
        var page = await board.OpenBoardAsync(p);
        await OpenAsync(page);
        await Option(page, "alice@default").CheckAsync();
        await Option(page, "bob@default").CheckAsync();
        await page.GetByTestId("directive-body").FillAsync("maybe");
        await page.GetByTestId("preview").ClickAsync();
        var release = new TaskCompletionSource();
        await page.RouteAsync("**/messages", async route =>
        {
            if (route.Request.Method != "POST") { await route.ContinueAsync(); return; }
            await release.Task;
            await route.AbortAsync();
        });
        try
        {
            await page.GetByTestId("send").ClickAsync();
            await Expect(Notice(page)).ToContainTextAsync("Sending");
            using (var http = board.Http(bob))
            {
                (await http.PostAsync(Routes.Fill(Routes.MeLeave, ("projectId", p.Id)), null)).EnsureSuccessStatusCode();
            }
            await Expect(Option(page, "bob@default")).ToHaveCountAsync(0, new() { Timeout = 10000 });
            await Expect(Notice(page)).ToContainTextAsync("Sending");
        }
        finally { release.TrySetResult(); }
        // The next refresh finds the changed recipients; the text and the other choice stay.
        await Expect(Notice(page)).ToContainTextAsync("Recipients changed", new() { Timeout = 10000 });
        await Expect(Notice(page)).ToContainTextAsync("Could not confirm delivery");
        await Expect(page.GetByTestId("send")).ToBeHiddenAsync();
        await Expect(page.GetByTestId("directive-body")).ToHaveValueAsync("maybe");
        await Expect(Option(page, "alice@default")).ToBeCheckedAsync();
    }

    [Fact]
    public async Task Exactly_fifty_addresses_are_accepted_by_the_server()
    {
        var p = await board.SeedProjectAsync("fifty", write: true);
        var seed = new ProjectSeed(board, p);
        var last = "";
        for (var i = 0; i < 50; i++) last = await seed.JoinAsync($"member{i:00}");
        var page = await board.OpenBoardAsync(p);
        await OpenAsync(page);
        var agents = page.Locator("input[name=to][value^=member]");
        await Expect(agents).ToHaveCountAsync(50);
        await agents.EvaluateAllAsync<object?>("boxes => boxes.forEach(box => box.click())");
        await page.GetByTestId("directive-body").FillAsync("to fifty");
        await page.GetByTestId("preview").ClickAsync();
        await page.GetByTestId("send").ClickAsync();
        await Expect(Notice(page)).ToHaveTextAsync("Sent");
        Assert.Equal(50, Assert.Single(await seed.InboxAsync(last), m => m.Body == "to fifty").To.Count);
    }
}
