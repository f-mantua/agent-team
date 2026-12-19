using AgentTeam.Contracts;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace AgentTeam.Board.Tests;

/// <summary>006 US5: the project switcher (contracts/board-switcher.md): `#token=…&amp;p=&lt;pid&gt;.&lt;token&gt;,…` in the link.</summary>
public sealed class SwitcherTests(BoardFixture board) : IClassFixture<BoardFixture>
{
    private static readonly LocatorAssertionsToBeVisibleOptions Within3s = new() { Timeout = 3000 };

    private static ILocator Switcher(IPage page) => page.GetByTestId("project-switcher");

    private static ILocator Rows(IPage page) => page.GetByTestId("feed").Locator("[data-testid^='msg-']");

    /// <summary>The link `team board --web` builds: the first project's access url plus the others in `p`.</summary>
    private static string LinkWithOthers(BoardProject current, params BoardProject[] others) =>
        current.AccessUrl + "&p=" + string.Join(',', others.Select(o => $"{o.Id}.{o.BoardToken}"));

    private async Task<IPage> OpenAsync(string url)
    {
        var page = await board.NewPageAsync();
        await page.GotoAsync(url);
        return page;
    }

    [Fact]
    public async Task Switching_changes_kanban_and_feed_the_address_bar_and_keeps_tokens_in_session_storage()
    {
        var alpha = await board.SeedProjectAsync("switch-alpha");
        var beta = await board.SeedProjectAsync("switch-beta");
        var alphaSeed = new ProjectSeed(board, alpha);
        var betaSeed = new ProjectSeed(board, beta);
        var alphaTask = await alphaSeed.CreateTaskAsync("Alpha only task");
        var betaTask = await betaSeed.CreateTaskAsync("Beta only task");
        await alphaSeed.SendAsync(alphaSeed.Human, ["human"], MessageType.Info, "alpha note");
        await betaSeed.SendAsync(betaSeed.Human, ["human"], MessageType.Info, "beta note");

        var page = await OpenAsync(LinkWithOthers(alpha, beta));

        await Expect(page.GetByTestId("project-name")).ToHaveTextAsync("switch-alpha");
        await Expect(Switcher(page)).ToBeVisibleAsync();
        await Expect(Switcher(page).Locator("option")).ToHaveTextAsync(["switch-alpha", "switch-beta"]);
        await Expect(page.GetByTestId($"card-{alphaTask.Number}")).ToContainTextAsync("Alpha only task");
        await Expect(page.GetByTestId("feed")).ToContainTextAsync("alpha note");
        Assert.Equal(board.PageUrl(alpha.Id), page.Url);

        await Switcher(page).SelectOptionAsync(new SelectOptionValue { Label = "switch-beta" });

        await Expect(page.GetByTestId("project-name")).ToHaveTextAsync("switch-beta");
        await Expect(page.GetByTestId($"card-{betaTask.Number}")).ToContainTextAsync("Beta only task");
        await Expect(page.GetByTestId("kanban")).Not.ToContainTextAsync("Alpha only task");
        await Expect(page.GetByTestId("feed")).ToContainTextAsync("beta note");
        await Expect(page.GetByTestId("feed")).Not.ToContainTextAsync("alpha note");
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
        Assert.Equal(board.PageUrl(beta.Id), page.Url);
        Assert.DoesNotContain("#", page.Url, StringComparison.Ordinal);
        Assert.DoesNotContain(beta.BoardToken, page.Url, StringComparison.Ordinal);
        Assert.Equal(beta.BoardToken, await page.EvaluateAsync<string>($"sessionStorage.getItem('agent-team.board-token.{beta.Id}')"));
        Assert.Equal(alpha.BoardToken, await page.EvaluateAsync<string>($"sessionStorage.getItem('agent-team.board-token.{alpha.Id}')"));
    }

    [Fact]
    public async Task The_event_stream_follows_the_selected_project()
    {
        var alpha = await board.SeedProjectAsync("stream-alpha");
        var beta = await board.SeedProjectAsync("stream-beta");
        var alphaSeed = new ProjectSeed(board, alpha);
        var betaSeed = new ProjectSeed(board, beta);
        var page = await OpenAsync(LinkWithOthers(alpha, beta));
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");

        await Switcher(page).SelectOptionAsync(new SelectOptionValue { Label = "stream-beta" });
        await Expect(page.GetByTestId("project-name")).ToHaveTextAsync("stream-beta");
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
        await alphaSeed.SendAsync(alphaSeed.Human, ["human"], MessageType.Info, "late alpha message");
        await betaSeed.SendAsync(betaSeed.Human, ["human"], MessageType.Info, "live beta message");

        await Expect(page.GetByTestId("feed")).ToContainTextAsync("live beta message", new() { Timeout = 5000 });
        await Expect(page.GetByTestId("feed")).Not.ToContainTextAsync("late alpha message");
        await Expect(Rows(page)).ToHaveCountAsync(1);
    }

    [Fact]
    public async Task Reloading_after_a_switch_stays_on_the_selected_project_with_the_switcher()
    {
        var alpha = await board.SeedProjectAsync("reload-alpha");
        var beta = await board.SeedProjectAsync("reload-beta");
        var page = await OpenAsync(LinkWithOthers(alpha, beta));
        await Expect(Switcher(page)).ToBeVisibleAsync();
        await Switcher(page).SelectOptionAsync(new SelectOptionValue { Label = "reload-beta" });
        await Expect(page.GetByTestId("project-name")).ToHaveTextAsync("reload-beta");

        await page.ReloadAsync();

        await Expect(page.GetByTestId("project-name")).ToHaveTextAsync("reload-beta");
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
        await Expect(Switcher(page).Locator("option")).ToHaveTextAsync(["reload-alpha", "reload-beta"]);
    }

    /// <summary>pr-reviewer, 006 finding 5: a new single-project link in the same tab must not keep the tokens of the old one.</summary>
    [Fact]
    public async Task A_fresh_single_project_link_in_the_same_tab_drops_the_projects_of_the_old_link()
    {
        var alpha = await board.SeedProjectAsync("tab-alpha");
        var beta = await board.SeedProjectAsync("tab-beta");
        var gamma = await board.SeedProjectAsync("tab-gamma");
        var page = await OpenAsync(LinkWithOthers(alpha, beta));
        await Expect(Switcher(page).Locator("option")).ToHaveCountAsync(2);

        await page.GotoAsync(gamma.AccessUrl);

        await Expect(page.GetByTestId("project-name")).ToHaveTextAsync("tab-gamma");
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
        await Expect(Switcher(page)).ToBeHiddenAsync(Within3sHidden);
        Assert.Null(await page.EvaluateAsync<string?>($"sessionStorage.getItem('agent-team.board-token.{alpha.Id}')"));
        Assert.Null(await page.EvaluateAsync<string?>($"sessionStorage.getItem('agent-team.board-token.{beta.Id}')"));
        Assert.Equal(gamma.BoardToken, await page.EvaluateAsync<string>($"sessionStorage.getItem('agent-team.board-token.{gamma.Id}')"));

        await page.ReloadAsync(); // no fragment now: the registry of this tab is restored, which is gamma only

        await Expect(page.GetByTestId("project-name")).ToHaveTextAsync("tab-gamma");
        await Expect(Switcher(page)).ToBeHiddenAsync(Within3sHidden);
    }

    [Fact]
    public async Task A_new_multi_project_link_replaces_the_projects_of_the_old_one()
    {
        var alpha = await board.SeedProjectAsync("repl-alpha");
        var beta = await board.SeedProjectAsync("repl-beta");
        var gamma = await board.SeedProjectAsync("repl-gamma");
        var delta = await board.SeedProjectAsync("repl-delta");
        var page = await OpenAsync(LinkWithOthers(alpha, beta));
        await Expect(Switcher(page).Locator("option")).ToHaveCountAsync(2);

        await page.GotoAsync(LinkWithOthers(gamma, delta));

        await Expect(Switcher(page).Locator("option")).ToHaveTextAsync(["repl-gamma", "repl-delta"]);
        Assert.Null(await page.EvaluateAsync<string?>($"sessionStorage.getItem('agent-team.board-token.{alpha.Id}')"));
    }

    /// <summary>Round 2 (tester probe): the same path with only another hash is not a document load.</summary>
    [Fact]
    public async Task A_fresh_link_to_the_same_board_path_replaces_the_registry_and_clears_the_fragment()
    {
        var alpha = await board.SeedProjectAsync("hash-alpha");
        var beta = await board.SeedProjectAsync("hash-beta");
        var page = await OpenAsync(LinkWithOthers(alpha, beta));
        await Expect(Switcher(page).Locator("option")).ToHaveCountAsync(2);
        Assert.DoesNotContain("#", page.Url, StringComparison.Ordinal);

        await page.EvaluateAsync($"location.hash = '{alpha.AccessUrl[alpha.AccessUrl.IndexOf('#', StringComparison.Ordinal)..]}'");

        await Expect(page.GetByTestId("project-name")).ToHaveTextAsync("hash-alpha");
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
        await Expect(Switcher(page)).ToBeHiddenAsync(Within3sHidden);
        Assert.DoesNotContain("#", page.Url, StringComparison.Ordinal);
        Assert.DoesNotContain(alpha.BoardToken, page.Url, StringComparison.Ordinal);
        Assert.Null(await page.EvaluateAsync<string?>($"sessionStorage.getItem('agent-team.board-token.{beta.Id}')"));
        Assert.Equal(alpha.BoardToken, await page.EvaluateAsync<string>($"sessionStorage.getItem('agent-team.board-token.{alpha.Id}')"));
    }

    [Fact]
    public async Task A_link_without_p_has_no_switcher()
    {
        var project = await board.SeedProjectAsync("alone");

        var page = await board.OpenBoardAsync(project);

        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
        await Expect(page.GetByTestId("project-name")).ToHaveTextAsync("alone");
        await Expect(Switcher(page)).ToBeHiddenAsync();
    }

    [Fact]
    public async Task A_token_the_server_refuses_removes_its_project_from_the_switcher()
    {
        var alpha = await board.SeedProjectAsync("refuse-alpha");
        var beta = await board.SeedProjectAsync("refuse-beta");
        using var human = board.Http(beta.HumanToken);
        (await human.DeleteAsync($"/api/v1/projects/{beta.Id}/board/access")).EnsureSuccessStatusCode();

        var page = await OpenAsync(LinkWithOthers(alpha, beta));

        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
        await Expect(page.GetByTestId("project-name")).ToHaveTextAsync("refuse-alpha");
        await Expect(Switcher(page)).ToBeHiddenAsync(new() { Timeout = 3000 });
        Assert.Null(await page.EvaluateAsync<string?>($"sessionStorage.getItem('agent-team.board-token.{beta.Id}')"));
    }

    [Fact]
    public async Task A_token_refused_after_the_page_loaded_shows_unauthorized_and_leaves_the_switcher()
    {
        var alpha = await board.SeedProjectAsync("late-alpha");
        var beta = await board.SeedProjectAsync("late-beta");
        var page = await OpenAsync(LinkWithOthers(alpha, beta));
        await Expect(Switcher(page).Locator("option")).ToHaveCountAsync(2);
        using var human = board.Http(beta.HumanToken);
        (await human.DeleteAsync($"/api/v1/projects/{beta.Id}/board/access")).EnsureSuccessStatusCode();

        await Switcher(page).SelectOptionAsync(new SelectOptionValue { Label = "late-beta" });

        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("unauthorized");
        await Switcher(page).SelectOptionAsync(new SelectOptionValue { Label = "late-alpha" });
        await Expect(page.GetByTestId("project-name")).ToHaveTextAsync("late-alpha");
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
        await Expect(Switcher(page)).ToBeHiddenAsync(Within3sHidden);
    }

    private static readonly LocatorAssertionsToBeHiddenOptions Within3sHidden = new() { Timeout = 3000 };

    [Fact]
    public async Task Entries_that_are_not_url_safe_are_ignored()
    {
        var alpha = await board.SeedProjectAsync("safe-alpha");

        var page = await OpenAsync(alpha.AccessUrl + "&p=" + Uri.EscapeDataString("x<script>.tok") + ",nodot,.empty");

        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
        await Expect(Switcher(page)).ToBeHiddenAsync();
        Assert.Equal(board.PageUrl(alpha.Id), page.Url);
    }
}
