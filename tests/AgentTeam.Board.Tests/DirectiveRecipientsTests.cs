using AgentTeam.Contracts;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace AgentTeam.Board.Tests;

/// <summary>T-40: the recipients of a human directive are chosen from the project's members, not typed.</summary>
public sealed class DirectiveRecipientsTests(BoardFixture board) : IClassFixture<BoardFixture>
{
    private static ILocator Option(IPage page, string address) => page.GetByTestId("to-" + address);

    private static Task OpenAsync(IPage page) => page.GetByTestId("directive-to").Locator("summary").ClickAsync(new() { Timeout = 5000 });

    private static async Task SendAsync(IPage page, string body)
    {
        await page.GetByTestId("message-kind").SelectOptionAsync("directive");
        await page.GetByTestId("directive-body").FillAsync(body);
        await page.GetByTestId("preview").ClickAsync();
        await page.GetByTestId("send").ClickAsync();
        await Expect(page.GetByTestId("confirm")).ToBeHiddenAsync();
        await Expect(page.Locator("#writer output")).ToHaveTextAsync("Sent");
    }

    [Fact]
    public async Task Members_are_listed_with_role_and_state_and_only_the_chosen_ones_receive()
    {
        var p = await board.SeedProjectAsync("choose", write: true);
        var seed = new ProjectSeed(board, p);
        await seed.CreateTeamAsync("frontend");
        await seed.CreateTeamAsync("vacant");
        var alice = await seed.JoinAsync("alice");
        var bob = await seed.JoinAsync("bob", Roles.Tester);
        var fay = await seed.JoinAsync("fay", team: "frontend");
        await seed.SetBusyAsync(bob);
        var page = await board.OpenBoardAsync(p);
        await OpenAsync(page);

        var row = page.GetByTestId("directive-to").Locator("label", new() { Has = Option(page, "bob@default") });
        await Expect(row).ToContainTextAsync("bob@default");
        await Expect(row).ToContainTextAsync("tester");
        await Expect(row).ToContainTextAsync("busy");
        await Expect(page.GetByTestId("directive-to").Locator("input")).ToHaveCountAsync(7); // @all, 3 teams, 3 agents
        await Expect(Option(page, "@vacant")).ToBeDisabledAsync(); // the server refuses a directive that reaches no one

        await Option(page, "bob@default").CheckAsync();
        await Option(page, "fay@frontend").CheckAsync();
        await Expect(page.GetByTestId("directive-to").Locator("summary")).ToContainTextAsync("bob@default, fay@frontend");
        await SendAsync(page, "for two");

        Assert.Empty(await seed.InboxAsync(alice));
        Assert.Equal("for two", Assert.Single(await seed.InboxAsync(bob)).Body);
        Assert.Equal("for two", Assert.Single(await seed.InboxAsync(fay)).Body);
        // A sent directive leaves no recipient selected for the next one.
        await Expect(Option(page, "bob@default")).Not.ToBeCheckedAsync();
        await Expect(page.GetByTestId("directive-to").Locator("summary")).Not.ToContainTextAsync("bob");
    }

    [Fact]
    public async Task All_and_team_reach_their_members_and_cover_the_single_choices()
    {
        var p = await board.SeedProjectAsync("broadcast", write: true);
        var seed = new ProjectSeed(board, p);
        await seed.CreateTeamAsync("frontend");
        var alice = await seed.JoinAsync("alice");
        var fay = await seed.JoinAsync("fay", team: "frontend");
        var page = await board.OpenBoardAsync(p);
        await OpenAsync(page);

        await Option(page, "fay@frontend").CheckAsync();
        await Option(page, "@frontend").CheckAsync();
        await Expect(Option(page, "fay@frontend")).ToBeDisabledAsync();
        await Expect(Option(page, "alice@default")).ToBeEnabledAsync();
        await SendAsync(page, "frontend only");
        Assert.Empty(await seed.InboxAsync(alice));
        Assert.Equal(["@frontend"], Assert.Single(await seed.InboxAsync(fay)).To);

        await Option(page, "@all").CheckAsync();
        await Expect(Option(page, "@frontend")).ToBeDisabledAsync();
        await Expect(Option(page, "alice@default")).ToBeDisabledAsync();
        await SendAsync(page, "everyone");
        var received = Assert.Single(await seed.InboxAsync(alice));
        Assert.Equal(["@all"], received.To);
        Assert.Equal(MessageType.Directive, received.Type);
        Assert.Contains(await seed.InboxAsync(fay), m => m.Body == "everyone");
    }

    [Fact]
    public async Task Preview_without_recipients_asks_for_one()
    {
        var p = await board.SeedProjectAsync("nobody", write: true);
        await new ProjectSeed(board, p).JoinAsync("alice");
        var page = await board.OpenBoardAsync(p);
        await page.GetByTestId("directive-body").FillAsync("to whom?");
        await page.GetByTestId("preview").ClickAsync();
        await Expect(page.Locator("#writer output")).ToContainTextAsync("Choose at least one recipient");
        await Expect(page.GetByTestId("confirm")).ToBeHiddenAsync();
        await Expect(Option(page, "@all")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task A_refresh_keeps_the_choice_and_a_recipient_that_leaves_cancels_the_preview()
    {
        var p = await board.SeedProjectAsync("refresh", write: true);
        var seed = new ProjectSeed(board, p);
        await seed.JoinAsync("alice");
        var bob = await seed.JoinAsync("bob");
        var page = await board.OpenBoardAsync(p);
        await OpenAsync(page);
        await Option(page, "alice@default").CheckAsync();
        await Option(page, "bob@default").CheckAsync();
        await page.GetByTestId("directive-body").FillAsync("draft");
        await page.GetByTestId("preview").ClickAsync();
        await Option(page, "bob@default").FocusAsync();

        await seed.JoinAsync("aaron"); // sorts before the others: the list is re-ordered around the focused row
        await Expect(Option(page, "aaron@default")).ToBeVisibleAsync(new() { Timeout = 10000 });
        await Expect(Option(page, "alice@default")).ToBeCheckedAsync();
        await Expect(Option(page, "bob@default")).ToBeCheckedAsync();
        await Expect(Option(page, "bob@default")).ToBeFocusedAsync();
        await Expect(page.GetByTestId("confirm")).ToBeVisibleAsync();

        using (var http = board.Http(bob))
        {
            (await http.PostAsync(Routes.Fill(Routes.MeLeave, ("projectId", p.Id)), null)).EnsureSuccessStatusCode();
        }
        await Expect(Option(page, "bob@default")).ToHaveCountAsync(0, new() { Timeout = 10000 });
        await Expect(page.GetByTestId("confirm")).ToBeHiddenAsync();
        await Expect(page.Locator("#writer output")).ToContainTextAsync("Recipients changed");
        await Expect(Option(page, "alice@default")).ToBeCheckedAsync();
        await Expect(page.GetByTestId("directive-body")).ToHaveValueAsync("draft");
    }

    [Theory]
    [InlineData(360)]
    [InlineData(390)]
    public async Task Keyboard_and_phone_width_can_choose_recipients(int width)
    {
        var p = await board.SeedProjectAsync("phone" + width, write: true);
        var seed = new ProjectSeed(board, p);
        await seed.JoinAsync("agent-with-a-long-name-0123456");
        var page = await board.NewPageAsync();
        await page.SetViewportSizeAsync(width, 800);
        await page.GotoAsync(p.AccessUrl);
        var summary = page.GetByTestId("directive-to").Locator("summary");
        await Expect(summary).ToBeVisibleAsync();
        await summary.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.PressAsync("Tab");
        await Expect(Option(page, "@all")).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Space");
        await Expect(Option(page, "@all")).ToBeCheckedAsync();
        await Expect(summary).ToContainTextAsync("@all");
        Assert.True((await summary.BoundingBoxAsync())!.Height >= 44);
        foreach (var label in await page.GetByTestId("directive-to").Locator("label").AllAsync())
        {
            Assert.True((await label.BoundingBoxAsync())!.Height >= 44);
        }
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
        await page.Keyboard.PressAsync("Escape");
        await Expect(Option(page, "@all")).ToBeHiddenAsync();
        await Expect(summary).ToBeFocusedAsync();
    }
}
