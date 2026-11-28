using AgentTeam.Contracts;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace AgentTeam.Board.Tests;

/// <summary>US4: the live message feed (contracts/board-ui.md "Feed row", spec FR-012–FR-015, SC-008).</summary>
public sealed class FeedTests(BoardFixture board) : IClassFixture<BoardFixture>
{
    private static readonly LocatorAssertionsToBeVisibleOptions Within3s = new() { Timeout = 3000 };

    private static ILocator Rows(IPage page) => page.GetByTestId("feed").Locator("[data-testid^='msg-']");

    [Fact]
    public async Task Rows_are_newest_first_with_time_sender_recipients_type_thread_and_text()
    {
        var project = await board.SeedProjectAsync("feed-rows");
        var seed = new ProjectSeed(board, project);
        var dev = await seed.JoinAsync("dev-1");
        await seed.JoinAsync("tester", Roles.Tester);
        var first = await seed.SendAsync(dev, ["tester"], MessageType.Info, "first one");
        var handoff = await seed.SendAsync(dev, ["tester"], MessageType.Handoff, "T-1 ready for test", thread: "login");
        var directive = await seed.SendAsync(seed.Human, ["dev-1"], MessageType.Directive, "stop and fix the build", priority: Priority.Urgent);

        var page = await board.OpenBoardAsync(project);

        await Expect(Rows(page)).ToHaveCountAsync(3);
        await Expect(Rows(page).Nth(0)).ToHaveAttributeAsync("data-testid", $"msg-{directive.Id}");
        await Expect(Rows(page).Nth(1)).ToHaveAttributeAsync("data-testid", $"msg-{handoff.Id}");
        await Expect(Rows(page).Nth(2)).ToHaveAttributeAsync("data-testid", $"msg-{first.Id}");

        var row = page.GetByTestId($"msg-{handoff.Id}");
        await Expect(row.GetByTestId("feed-time")).Not.ToBeEmptyAsync();
        await Expect(row.GetByTestId("feed-from")).ToHaveTextAsync("dev-1");
        await Expect(row.GetByTestId("feed-to")).ToHaveTextAsync("tester");
        await Expect(row.GetByTestId("feed-type")).ToHaveTextAsync("handoff");
        await Expect(row.GetByTestId("feed-thread")).ToHaveTextAsync("login");
        await Expect(row.GetByTestId("feed-body")).ToHaveTextAsync("T-1 ready for test");
        await Expect(row.GetByTestId("feed-priority")).ToHaveCountAsync(0);

        var urgent = page.GetByTestId($"msg-{directive.Id}");
        await Expect(urgent.GetByTestId("feed-type")).ToHaveClassAsync(new System.Text.RegularExpressions.Regex(@"\btype-directive\b"));
        await Expect(urgent.GetByTestId("feed-priority")).ToHaveTextAsync("urgent");
    }

    [Fact]
    public async Task Line_breaks_are_kept_and_long_text_is_collapsed_with_more()
    {
        var project = await board.SeedProjectAsync("feed-text");
        var seed = new ProjectSeed(board, project);
        var dev = await seed.JoinAsync("dev-1");
        var shortMessage = await seed.SendAsync(dev, ["human"], MessageType.Info, "line one\nline two");
        var longBody = string.Join("\n", Enumerable.Range(1, 40).Select(i => $"log line {i}"));
        var longMessage = await seed.SendAsync(dev, ["human"], MessageType.Info, longBody);

        var page = await board.OpenBoardAsync(project);

        var shortBody = page.GetByTestId($"msg-{shortMessage.Id}").GetByTestId("feed-body");
        await Expect(shortBody).ToBeVisibleAsync();
        Assert.Equal("line one\nline two", await shortBody.InnerTextAsync());
        await Expect(page.GetByTestId($"msg-{shortMessage.Id}").GetByTestId("feed-expand")).ToHaveCountAsync(0);

        var row = page.GetByTestId($"msg-{longMessage.Id}");
        var collapsedHeight = (await row.GetByTestId("feed-body").BoundingBoxAsync())!.Height;
        await row.GetByTestId("feed-expand").ClickAsync();
        await Expect(row.GetByTestId("feed-body")).ToContainTextAsync("log line 40");
        var expandedHeight = (await row.GetByTestId("feed-body").BoundingBoxAsync())!.Height;
        Assert.True(expandedHeight > collapsedHeight * 2, $"expanded {expandedHeight}px vs collapsed {collapsedHeight}px");
    }

    [Fact]
    public async Task A_new_message_appears_at_the_top_within_3_seconds()
    {
        var project = await board.SeedProjectAsync("feed-live");
        var seed = new ProjectSeed(board, project);
        var dev = await seed.JoinAsync("dev-1");
        await seed.SendAsync(dev, ["human"], MessageType.Info, "old");
        var page = await board.OpenBoardAsync(project);
        await Expect(Rows(page)).ToHaveCountAsync(1);
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");

        var fresh = await seed.SendAsync(dev, ["human"], MessageType.Bug, "it crashes");

        await Expect(page.GetByTestId($"msg-{fresh.Id}")).ToBeVisibleAsync(Within3s);
        await Expect(Rows(page).Nth(0)).ToHaveAttributeAsync("data-testid", $"msg-{fresh.Id}");
        await Expect(Rows(page)).ToHaveCountAsync(2);
    }

    [Fact]
    public async Task Filters_by_agent_thread_and_type_apply_to_later_messages_too()
    {
        var project = await board.SeedProjectAsync("feed-filters");
        var seed = new ProjectSeed(board, project);
        var dev1 = await seed.JoinAsync("dev-1");
        var dev2 = await seed.JoinAsync("dev-2");
        var tester = await seed.JoinAsync("tester", Roles.Tester);
        var toTester = await seed.SendAsync(dev1, ["tester"], MessageType.Handoff, "ready", thread: "login");
        var fromTester = await seed.SendAsync(tester, ["dev-2"], MessageType.Bug, "broken", thread: "cart");
        var other = await seed.SendAsync(dev1, ["dev-2"], MessageType.Info, "lunch?", thread: "misc");
        var page = await board.OpenBoardAsync(project);
        await Expect(Rows(page)).ToHaveCountAsync(3);
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");

        await page.GetByTestId("feed-filter-agent").SelectOptionAsync("tester");
        await Expect(Rows(page)).ToHaveCountAsync(2);
        await Expect(page.GetByTestId($"msg-{other.Id}")).ToHaveCountAsync(0);
        var laterForTester = await seed.SendAsync(dev2, ["tester"], MessageType.Question, "can you check?");
        var laterOther = await seed.SendAsync(dev2, ["dev-1"], MessageType.Info, "not for tester");
        await Expect(page.GetByTestId($"msg-{laterForTester.Id}")).ToBeVisibleAsync(Within3s);
        await Expect(page.GetByTestId($"msg-{laterOther.Id}")).ToHaveCountAsync(0);

        await page.GetByTestId("feed-filter-agent").SelectOptionAsync("");
        await page.GetByTestId("feed-filter-thread").FillAsync("cart");
        await page.GetByTestId("feed-filter-thread").PressAsync("Enter");
        await Expect(Rows(page)).ToHaveCountAsync(1);
        await Expect(page.GetByTestId($"msg-{fromTester.Id}")).ToBeVisibleAsync();

        await page.GetByTestId("feed-filter-thread").FillAsync("");
        await page.GetByTestId("feed-filter-thread").PressAsync("Enter");
        await page.GetByTestId("feed-filter-type").SelectOptionAsync("handoff");
        await Expect(Rows(page)).ToHaveCountAsync(1);
        await Expect(page.GetByTestId($"msg-{toTester.Id}")).ToBeVisibleAsync();
        var laterHandoff = await seed.SendAsync(dev1, ["dev-2"], MessageType.Handoff, "your turn");
        var laterInfo = await seed.SendAsync(dev1, ["dev-2"], MessageType.Info, "fyi");
        await Expect(page.GetByTestId($"msg-{laterHandoff.Id}")).ToBeVisibleAsync(Within3s);
        await Expect(page.GetByTestId($"msg-{laterInfo.Id}")).ToHaveCountAsync(0);
        await Expect(Rows(page)).ToHaveCountAsync(2);
    }

    [Fact]
    public async Task Load_older_pages_back_through_history_without_duplicates()
    {
        var project = await board.SeedProjectAsync("feed-paging");
        var seed = new ProjectSeed(board, project);
        var dev = await seed.JoinAsync("dev-1");
        var sent = new List<MessageDto>();
        for (var i = 0; i < 60; i++)
        {
            sent.Add(await seed.SendAsync(dev, ["human"], MessageType.Info, $"message {i}"));
        }

        var page = await board.OpenBoardAsync(project);

        await Expect(Rows(page)).ToHaveCountAsync(50);
        await Expect(page.GetByTestId($"msg-{sent[0].Id}")).ToHaveCountAsync(0);
        await page.GetByTestId("feed-more").ClickAsync();
        await Expect(Rows(page)).ToHaveCountAsync(60);
        await Expect(Rows(page).Last).ToHaveAttributeAsync("data-testid", $"msg-{sent[0].Id}");
        await Expect(page.GetByTestId("feed-more")).ToBeHiddenAsync();
        var ids = await Rows(page).EvaluateAllAsync<string[]>("rows => rows.map(r => r.dataset.testid)");
        Assert.Equal(ids.Length, ids.Distinct().Count());
    }

    [Fact]
    public async Task Hostile_message_text_is_shown_literally_and_never_executed()
    {
        var project = await board.SeedProjectAsync("feed-hostile");
        var seed = new ProjectSeed(board, project);
        var dev = await seed.JoinAsync("dev-1");
        const string hostile = "<img src=x onerror=\"window.__pwned = true\"><script>window.__pwned = true</script><b>bold</b>";
        var before = await seed.SendAsync(dev, ["human"], MessageType.Info, hostile);
        var page = await board.OpenBoardAsync(project);
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
        var live = await seed.SendAsync(dev, ["human"], MessageType.Info, hostile);

        foreach (var message in new[] { before, live })
        {
            var row = page.GetByTestId($"msg-{message.Id}");
            await Expect(row.GetByTestId("feed-body")).ToHaveTextAsync(hostile, new() { Timeout = 3000 });
            await Expect(row.Locator("img, script, b")).ToHaveCountAsync(0);
        }
        Assert.False(await page.EvaluateAsync<bool>("() => window.__pwned === true"));
    }
}
