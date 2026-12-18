using System.Text.Json;
using AgentTeam.Contracts;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace AgentTeam.Board.Tests;

/// <summary>007 US2 (T006): the menu, the routes under /board/{pid} and the focused views (contracts/board-ui.md Menu, Routes).</summary>
public sealed class NavigationTests(BoardFixture board) : IClassFixture<BoardFixture>
{
    private static readonly string[] Items = ["overview", "kanban", "questions", "agents", "feed"];

    private static ILocator Nav(IPage page, string item) => page.GetByTestId($"nav-{item}");

    private async Task<IPage> OpenAsync(BoardProject project)
    {
        var page = await board.OpenBoardAsync(project);
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
        return page;
    }

    /// <summary>Loads another path of the same project in the same tab (the token stays in sessionStorage).</summary>
    private async Task GoAsync(IPage page, BoardProject project, string subPath)
    {
        await page.GotoAsync(board.PageUrl(project.Id) + subPath);
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
    }

    private static async Task ExpectCurrentAsync(IPage page, string item)
    {
        foreach (var other in Items)
        {
            if (other == item)
            {
                await Expect(Nav(page, other)).ToHaveAttributeAsync("aria-current", "page");
            }
            else
            {
                await Expect(Nav(page, other)).Not.ToHaveAttributeAsync("aria-current", "page");
            }
        }
    }

    [Fact]
    public async Task The_menu_has_five_items_and_overview_is_the_default_page_as_today()
    {
        var project = await board.SeedProjectAsync("nav-menu");
        var page = await OpenAsync(project);

        foreach (var item in Items)
        {
            await Expect(Nav(page, item)).ToBeVisibleAsync();
        }
        await ExpectCurrentAsync(page, "overview");
        await Expect(page.GetByTestId("kanban")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("team")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("feed")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("questions")).ToBeHiddenAsync();
        await Expect(page.GetByTestId("agents")).ToBeHiddenAsync();
        Assert.Equal(board.PageUrl(project.Id), page.Url);
    }

    [Fact]
    public async Task Clicking_the_menu_shows_each_view_with_its_address_and_aria_current()
    {
        var project = await board.SeedProjectAsync("nav-click");
        var seed = new ProjectSeed(board, project);
        await seed.JoinAsync("nav-dev");
        var page = await OpenAsync(project);

        await Nav(page, "kanban").ClickAsync();
        await Expect(page.GetByTestId("kanban")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("team")).ToBeHiddenAsync();
        await Expect(page.GetByTestId("feed")).ToBeHiddenAsync();
        await ExpectCurrentAsync(page, "kanban");
        Assert.Equal(board.PageUrl(project.Id) + "/kanban", page.Url);

        await Nav(page, "questions").ClickAsync();
        await Expect(page.GetByTestId("questions")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("kanban")).ToBeHiddenAsync();
        await ExpectCurrentAsync(page, "questions");
        Assert.Equal(board.PageUrl(project.Id) + "/questions", page.Url);

        await Nav(page, "agents").ClickAsync();
        await Expect(page.GetByTestId("agents")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("agent-row-nav-dev")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("questions")).ToBeHiddenAsync();
        await ExpectCurrentAsync(page, "agents");
        Assert.Equal(board.PageUrl(project.Id) + "/agents", page.Url);

        await Nav(page, "feed").ClickAsync();
        await Expect(page.GetByTestId("feed-full")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("agents")).ToBeHiddenAsync();
        await Expect(page.GetByTestId("kanban")).ToBeHiddenAsync();
        await ExpectCurrentAsync(page, "feed");
        Assert.Equal(board.PageUrl(project.Id) + "/feed", page.Url);

        await Nav(page, "overview").ClickAsync();
        await Expect(page.GetByTestId("kanban")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("team")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("feed")).ToBeVisibleAsync();
        await ExpectCurrentAsync(page, "overview");
        Assert.Equal(board.PageUrl(project.Id), page.Url);
    }

    [Theory]
    [InlineData("/kanban", "kanban", "kanban")]
    [InlineData("/questions", "questions", "questions")]
    [InlineData("/agents", "agents", "agents")]
    [InlineData("/feed", "feed", "feed-full")]
    public async Task Reloading_a_view_lands_on_the_same_view(string subPath, string item, string testId)
    {
        var project = await board.SeedProjectAsync("nav-reload" + item);
        var page = await OpenAsync(project);

        await GoAsync(page, project, subPath); // a full page load of that address

        await Expect(page.GetByTestId(testId)).ToBeVisibleAsync();
        await ExpectCurrentAsync(page, item);
        await page.ReloadAsync();
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
        await Expect(page.GetByTestId(testId)).ToBeVisibleAsync();
        await ExpectCurrentAsync(page, item);
        Assert.Equal(board.PageUrl(project.Id) + subPath, page.Url);
    }

    [Fact]
    public async Task Back_and_forward_render_the_views_again()
    {
        var project = await board.SeedProjectAsync("nav-history");
        var page = await OpenAsync(project);
        await Nav(page, "kanban").ClickAsync();
        await Nav(page, "agents").ClickAsync();
        await Expect(page.GetByTestId("agents")).ToBeVisibleAsync();

        await page.GoBackAsync();
        await Expect(page.GetByTestId("kanban")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("agents")).ToBeHiddenAsync();
        await ExpectCurrentAsync(page, "kanban");

        await page.GoBackAsync();
        await Expect(page.GetByTestId("team")).ToBeVisibleAsync();
        await ExpectCurrentAsync(page, "overview");

        await page.GoForwardAsync();
        await ExpectCurrentAsync(page, "kanban");
        await page.GoForwardAsync();
        await Expect(page.GetByTestId("agents")).ToBeVisibleAsync();
        await ExpectCurrentAsync(page, "agents");
    }

    [Theory]
    [InlineData("/nonsense")]
    [InlineData("/kanban/extra")]
    [InlineData("/agents/dev/extra")]
    public async Task An_unknown_sub_path_shows_the_overview(string subPath)
    {
        var project = await board.SeedProjectAsync("nav-unknown" + subPath.Length);
        var page = await OpenAsync(project);

        await GoAsync(page, project, subPath);

        await Expect(page.GetByTestId("team")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("kanban")).ToBeVisibleAsync();
        await ExpectCurrentAsync(page, "overview");
    }

    [Fact]
    public async Task No_token_is_ever_in_the_address_and_the_link_still_opens_on_a_view()
    {
        var project = await board.SeedProjectAsync("nav-token");
        var page = await OpenAsync(project);

        foreach (var item in Items)
        {
            await Nav(page, item).ClickAsync();
            Assert.DoesNotContain(project.BoardToken, page.Url, StringComparison.Ordinal);
            Assert.DoesNotContain("#", page.Url, StringComparison.Ordinal);
        }

        // A link with the token in the fragment opens on the view named in its path and strips the fragment.
        var fresh = await board.NewPageAsync();
        await fresh.GotoAsync(board.PageUrl(project.Id) + "/kanban" + project.AccessUrl[project.AccessUrl.IndexOf('#', StringComparison.Ordinal)..]);
        await Expect(fresh.GetByTestId("conn")).ToHaveTextAsync("live");
        await ExpectCurrentAsync(fresh, "kanban");
        Assert.Equal(board.PageUrl(project.Id) + "/kanban", fresh.Url);
    }

    [Fact]
    public async Task The_agent_view_opens_from_the_agents_list_and_by_address_an_unknown_agent_shows_the_list()
    {
        var project = await board.SeedProjectAsync("nav-agent");
        var seed = new ProjectSeed(board, project);
        await seed.JoinAsync("nav-dev", Roles.Dev);
        var page = await OpenAsync(project);

        await Nav(page, "agents").ClickAsync();
        await page.GetByTestId("agent-row-nav-dev").ClickAsync();

        await Expect(page.GetByTestId("agent-view")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("agent-view")).ToContainTextAsync("nav-dev");
        await ExpectCurrentAsync(page, "agents");
        Assert.Equal(board.PageUrl(project.Id) + "/agents/nav-dev", page.Url);

        await page.GoBackAsync();
        await Expect(page.GetByTestId("agents")).ToBeVisibleAsync();
        await page.GoForwardAsync();
        await Expect(page.GetByTestId("agent-view")).ToBeVisibleAsync();

        await GoAsync(page, project, "/agents/nobody");
        await Expect(page.GetByTestId("agents")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("agent-view")).ToBeHiddenAsync();
        await ExpectCurrentAsync(page, "agents");
    }

    [Fact]
    public async Task The_switcher_keeps_the_current_view_and_an_agent_view_falls_back_to_the_agents_list()
    {
        var alpha = await board.SeedProjectAsync("nav-switch-alpha");
        var beta = await board.SeedProjectAsync("nav-switch-beta");
        await new ProjectSeed(board, alpha).JoinAsync("only-in-alpha");
        await new ProjectSeed(board, beta).JoinAsync("only-in-beta");
        var page = await board.NewPageAsync();
        await page.GotoAsync(alpha.AccessUrl + "&p=" + $"{beta.Id}.{beta.BoardToken}");
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
        await Expect(page.GetByTestId("project-switcher")).ToBeVisibleAsync();

        await Nav(page, "kanban").ClickAsync();
        await page.GetByTestId("project-switcher").SelectOptionAsync(new SelectOptionValue { Label = "nav-switch-beta" });

        await Expect(page.GetByTestId("project-name")).ToHaveTextAsync("nav-switch-beta");
        await ExpectCurrentAsync(page, "kanban");
        await Expect(page.GetByTestId("team")).ToBeHiddenAsync();
        Assert.Equal(board.PageUrl(beta.Id) + "/kanban", page.Url);

        await Nav(page, "agents").ClickAsync();
        await page.GetByTestId("agent-row-only-in-beta").ClickAsync();
        await Expect(page.GetByTestId("agent-view")).ToBeVisibleAsync();
        await page.GetByTestId("project-switcher").SelectOptionAsync(new SelectOptionValue { Label = "nav-switch-alpha" });

        await Expect(page.GetByTestId("project-name")).ToHaveTextAsync("nav-switch-alpha");
        await Expect(page.GetByTestId("agents")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("agent-view")).ToBeHiddenAsync();
        Assert.Equal(board.PageUrl(alpha.Id) + "/agents", page.Url);
    }

    // ---------- T009: the questions count (GET /questions/open is stubbed until the server has it, T-33) ----------

    private sealed class OpenQuestionsStub
    {
        public List<object> Questions { get; } = [];
    }

    private static async Task StubOpenQuestionsAsync(IPage page, OpenQuestionsStub stub) =>
        await page.RouteAsync("**/questions/open", async route =>
            await route.FulfillAsync(new RouteFulfillOptions
            {
                ContentType = "application/json",
                Body = JsonSerializer.Serialize(new { questions = stub.Questions }, TeamJson.Options),
            }));

    private static object OpenQuestion(string id, string from) => new
    {
        question = new
        {
            id,
            projectId = "p",
            from = $"{from}@default",
            to = new[] { "human" },
            type = "question",
            thread = "t",
            body = "Bash: npm test",
            createdAt = DateTimeOffset.UtcNow,
        },
        kind = "permission",
        expiresAt = (DateTimeOffset?)null,
    };

    [Fact]
    public async Task The_questions_item_shows_the_open_count_hidden_at_zero_and_follows_events()
    {
        var project = await board.SeedProjectAsync("nav-count");
        var seed = new ProjectSeed(board, project);
        var token = await seed.JoinAsync("asker");
        var stub = new OpenQuestionsStub();
        var page = await board.NewPageAsync();
        await StubOpenQuestionsAsync(page, stub);
        await page.GotoAsync(project.AccessUrl);
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
        await Expect(page.GetByTestId("nav-questions-count")).ToBeHiddenAsync();

        stub.Questions.Add(OpenQuestion("q1", "asker"));
        stub.Questions.Add(OpenQuestion("q2", "asker"));
        await seed.SendAsync(token, ["human"], MessageType.Question, "may I?"); // the event makes the page ask again

        await Expect(page.GetByTestId("nav-questions-count")).ToHaveTextAsync("2", new() { Timeout = 3000 });

        stub.Questions.RemoveAt(0);
        // question.closed is sent by the server (T-33); until then any message event refreshes the count.
        await seed.SendAsync(token, ["human"], MessageType.Info, "ping");
        await Expect(page.GetByTestId("nav-questions-count")).ToHaveTextAsync("1", new() { Timeout = 3000 });

        stub.Questions.Clear();
        await seed.SendAsync(token, ["human"], MessageType.Info, "ping 2");
        await Expect(page.GetByTestId("nav-questions-count")).ToBeHiddenAsync(new() { Timeout = 3000 });
    }
}
