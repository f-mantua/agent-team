using System.Text.Json;
using AgentTeam.Contracts;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace AgentTeam.Board.Tests;

/// <summary>QA acceptance probes for the recipients of a directive (T-40).</summary>
public sealed class QaRecipients40Tests(BoardFixture board) : IClassFixture<BoardFixture>
{
    private static ILocator Option(IPage page, string address) => page.GetByTestId("to-" + address);
    private static ILocator Summary(IPage page) => page.GetByTestId("directive-to").Locator("summary");
    private static ILocator Notice(IPage page) => page.Locator("#writer output");

    private async Task LeaveAsync(BoardProject p, string token)
    {
        using var http = board.Http(token);
        (await http.PostAsync(Routes.Fill(Routes.MeLeave, ("projectId", p.Id)), null)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task An_agent_that_leaves_and_rejoins_is_not_selected_again()
    {
        var p = await board.SeedProjectAsync("rejoin", write: true);
        var seed = new ProjectSeed(board, p);
        var alice = await seed.JoinAsync("alice");
        var bob = await seed.JoinAsync("bob");
        var page = await board.OpenBoardAsync(p);
        await Summary(page).ClickAsync();
        await Option(page, "alice@default").CheckAsync();
        await Option(page, "bob@default").CheckAsync();
        await page.GetByTestId("directive-body").FillAsync("after rejoin");
        await page.GetByTestId("preview").ClickAsync();
        await LeaveAsync(p, bob);
        await Expect(Option(page, "bob@default")).ToHaveCountAsync(0, new() { Timeout = 10000 });
        await Expect(page.GetByTestId("send")).ToBeHiddenAsync();

        bob = await seed.JoinAsync("bob");
        await Expect(Option(page, "bob@default")).ToBeVisibleAsync(new() { Timeout = 10000 });
        await Expect(Option(page, "bob@default")).Not.ToBeCheckedAsync();
        await Expect(Option(page, "alice@default")).ToBeCheckedAsync();
        await page.GetByTestId("preview").ClickAsync();
        await Expect(page.GetByTestId("confirm")).Not.ToContainTextAsync("bob");
        await page.GetByTestId("send").ClickAsync();
        await Expect(Notice(page)).ToHaveTextAsync("Sent");
        Assert.Single(await seed.InboxAsync(alice), m => m.Body == "after rejoin");
        Assert.DoesNotContain(await seed.InboxAsync(bob), m => m.Body == "after rejoin");
    }

    [Fact]
    public async Task A_project_switch_drops_the_draft_even_with_the_same_agent_name()
    {
        var a = await board.SeedProjectAsync("qa-alpha", write: true);
        var b = await board.SeedProjectAsync("qa-beta");
        await new ProjectSeed(board, a).JoinAsync("alice");
        await new ProjectSeed(board, b).JoinAsync("alice");
        var page = await board.NewPageAsync();
        await page.GotoAsync(a.AccessUrl + $"&p={b.Id}.{b.BoardToken}");
        var picker = page.GetByTestId("project-switcher");
        await Expect(picker).ToBeVisibleAsync();
        await Summary(page).ClickAsync();
        await Option(page, "alice@default").CheckAsync();
        await page.GetByTestId("directive-body").FillAsync("for alpha");
        await page.GetByTestId("preview").ClickAsync();
        await Expect(page.GetByTestId("send")).ToBeVisibleAsync();

        await picker.SelectOptionAsync(new SelectOptionValue { Label = b.Name });
        await Expect(page.GetByTestId("project-name")).ToHaveTextAsync(b.Name);
        await Expect(page.Locator("#writer")).ToBeHiddenAsync(); // the link writes to alpha only
        await picker.SelectOptionAsync(new SelectOptionValue { Label = a.Name });
        await Expect(page.GetByTestId("project-name")).ToHaveTextAsync(a.Name);

        await Expect(page.GetByTestId("send")).ToBeHiddenAsync();
        await Expect(page.GetByTestId("directive-body")).ToHaveValueAsync("");
        await Expect(Summary(page)).ToHaveTextAsync("Choose recipients");
        await Summary(page).ClickAsync();
        await Expect(Option(page, "alice@default")).ToHaveCountAsync(1);
        await Expect(Option(page, "alice@default")).Not.ToBeCheckedAsync();
    }

    [Fact]
    public async Task What_is_covered_is_not_sent_twice_and_comes_back_when_uncovered()
    {
        var p = await board.SeedProjectAsync("covered", write: true);
        var seed = new ProjectSeed(board, p);
        await seed.CreateTeamAsync("frontend");
        var alice = await seed.JoinAsync("alice");
        await seed.JoinAsync("fay", team: "frontend");
        var page = await board.OpenBoardAsync(p);
        await Summary(page).ClickAsync();
        await Option(page, "alice@default").CheckAsync();
        await Option(page, "fay@frontend").CheckAsync();
        await Option(page, "@frontend").CheckAsync();
        await Expect(Summary(page)).ToHaveTextAsync("Recipients: @frontend, alice@default");
        await Option(page, "@all").CheckAsync();
        await Expect(Summary(page)).ToHaveTextAsync("Recipients: @all");

        await page.GetByTestId("directive-body").FillAsync("once");
        await page.GetByTestId("preview").ClickAsync();
        var request = await page.RunAndWaitForRequestAsync(() => page.GetByTestId("send").ClickAsync(),
            r => r.Method == "POST" && r.Url.EndsWith("/messages", StringComparison.Ordinal));
        using var sent = JsonDocument.Parse(request.PostData!);
        Assert.Equal(["@all"], sent.RootElement.GetProperty("to").EnumerateArray().Select(x => x.GetString()));
        await Expect(Notice(page)).ToHaveTextAsync("Sent");
        Assert.Single(await seed.InboxAsync(alice), m => m.Body == "once");

        // Nothing stays selected or disabled after sending; unchecking @all gives the single choice back.
        await Expect(Option(page, "alice@default")).ToBeEnabledAsync();
        await Option(page, "alice@default").CheckAsync();
        await Option(page, "@all").CheckAsync();
        await Option(page, "@all").UncheckAsync();
        await Expect(Summary(page)).ToHaveTextAsync("Recipients: alice@default");
    }

    [Fact]
    public async Task Keyboard_only_on_a_phone_from_choice_to_sent()
    {
        var p = await board.SeedProjectAsync("keys", write: true);
        var seed = new ProjectSeed(board, p);
        await seed.CreateTeamAsync("team-with-quite-a-long-name-0123456789");
        var tokens = new List<string>();
        for (var i = 0; i < 12; i++)
            tokens.Add(await seed.JoinAsync($"agent-with-a-long-name-01234-{i:00}", team: i % 2 == 0 ? null : "team-with-quite-a-long-name-0123456789"));
        var page = await board.NewPageAsync();
        await page.SetViewportSizeAsync(360, 640);
        await page.GotoAsync(p.AccessUrl);
        await Summary(page).FocusAsync();
        await page.Keyboard.PressAsync("Space");
        for (var i = 0; i < 4; i++) await page.Keyboard.PressAsync("Tab"); // @all, two teams, first agent
        await page.Keyboard.PressAsync("Space");
        await Expect(Option(page, "agent-with-a-long-name-01234-00@default")).ToBeCheckedAsync();
        await page.Keyboard.PressAsync("Escape");
        await Expect(Summary(page)).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Tab");
        await Expect(page.GetByTestId("directive-body")).ToBeFocusedAsync();
        await page.Keyboard.TypeAsync("typed");
        await page.Keyboard.PressAsync("Tab");
        await Expect(page.GetByTestId("preview")).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.GetByTestId("send")).ToBeVisibleAsync();
        var wide = await page.EvaluateAsync<string[]>("""
            () => [...document.querySelectorAll('#writer, #writer *')].filter(e => e.getBoundingClientRect().right > innerWidth + 0.5)
                .map(e => `${e.tagName}.${e.className}[${e.dataset.testid ?? ''}] ${Math.round(e.getBoundingClientRect().right)}`)
            """);
        await page.Keyboard.PressAsync("Tab");
        await page.Keyboard.PressAsync("Tab");
        await Expect(page.GetByTestId("send")).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(Notice(page)).ToHaveTextAsync("Sent");
        Assert.Single(await seed.InboxAsync(tokens[0]), m => m.Body == "typed");
        Assert.DoesNotContain(await seed.InboxAsync(tokens[2]), m => m.Body == "typed");
        Assert.True(wide.Length == 0, string.Join('\n', wide));
    }

    [Fact]
    public async Task Preview_limits_addresses_after_grouping_covered_agents()
    {
        var p = await board.SeedProjectAsync("limit", write: true);
        var seed = new ProjectSeed(board, p);
        for (var i = 0; i < 51; i++) await seed.JoinAsync($"member{i:00}");
        var page = await board.OpenBoardAsync(p);
        await Summary(page).ClickAsync();
        var agents = page.Locator("input[name=to][value^=member]");
        await Expect(agents).ToHaveCountAsync(51);
        await agents.EvaluateAllAsync<object?>("boxes => boxes.forEach(box => box.click())");
        await page.GetByTestId("directive-body").FillAsync("limit");
        await page.GetByTestId("preview").ClickAsync();
        await Expect(page.GetByTestId("send")).ToBeHiddenAsync();
        await Expect(Notice(page)).ToContainTextAsync("50");
        await Expect(Notice(page)).ToContainTextAsync("@all");
        await Expect(Notice(page)).ToContainTextAsync("@team");

        await Option(page, "member50@default").UncheckAsync();
        await page.GetByTestId("preview").ClickAsync();
        await Expect(page.GetByTestId("send")).ToBeVisibleAsync();
        await Option(page, "member50@default").CheckAsync();
        await Option(page, "@default").CheckAsync();
        await page.GetByTestId("preview").ClickAsync();
        await Expect(page.GetByTestId("send")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("confirm")).Not.ToContainTextAsync("member50");
    }

    [Fact]
    public async Task An_unconfirmed_delivery_stays_visible_when_a_recipient_leaves()
    {
        var p = await board.SeedProjectAsync("unconfirmed", write: true);
        var seed = new ProjectSeed(board, p);
        var alice = await seed.JoinAsync("alice");
        var bob = await seed.JoinAsync("bob");
        var page = await board.OpenBoardAsync(p);
        await Summary(page).ClickAsync();
        await Option(page, "alice@default").CheckAsync();
        await Option(page, "bob@default").CheckAsync();
        await page.GetByTestId("directive-body").FillAsync("maybe");
        await page.GetByTestId("preview").ClickAsync();
        // The server receives it, the answer is lost.
        await page.RouteAsync("**/messages", async route =>
        {
            if (route.Request.Method != "POST") { await route.ContinueAsync(); return; }
            await route.FetchAsync();
            await route.AbortAsync();
        });
        await page.GetByTestId("send").ClickAsync();
        await Expect(Notice(page)).ToContainTextAsync("Could not confirm delivery");
        Assert.Single(await seed.InboxAsync(alice), m => m.Body == "maybe");
        await LeaveAsync(p, bob);
        await Expect(Option(page, "bob@default")).ToHaveCountAsync(0, new() { Timeout = 10000 });
        var notice = await Notice(page).TextContentAsync();
        // Doing what the notice says sends a new message (new idempotency key).
        await page.UnrouteAsync("**/messages");
        await page.GetByTestId("preview").ClickAsync();
        await page.GetByTestId("send").ClickAsync();
        await Expect(Notice(page)).ToHaveTextAsync("Sent");
        var copies = (await seed.InboxAsync(alice)).Count(m => m.Body == "maybe");
        Assert.True(notice!.Contains("Could not confirm delivery", StringComparison.Ordinal),
            $"Notice: '{notice}'. Following it, alice has the directive {copies} times.");
    }
}
