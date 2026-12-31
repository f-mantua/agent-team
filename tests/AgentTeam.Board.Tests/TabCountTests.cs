using AgentTeam.Contracts;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace AgentTeam.Board.Tests;

public sealed class TabCountTests(BoardFixture board) : IClassFixture<BoardFixture>
{
    static async Task CheckAsync(IPage page, BoardProject project, int count)
    {
        var prefix = count == 0 ? "" : $"({count}) ";
        await Expect(page).ToHaveTitleAsync($"{prefix}{project.Name} · Agent Team board", new() { Timeout = 12000 });
        var icon = page.Locator("link[rel=icon]");
        var badge = page.GetByTestId("nav-attention-count");
        if (count == 0)
        {
            await Expect(icon).ToHaveAttributeAsync("href", "data:,");
            await Expect(badge).ToBeHiddenAsync();
        }
        else
        {
            await Expect(icon).Not.ToHaveAttributeAsync("href", "data:,");
            await Expect(badge).ToHaveTextAsync(count.ToString());
            await Expect(badge).ToBeVisibleAsync();
        }
    }

    [Fact]
    public async Task Background_tab_tracks_external_answers_and_blocked_tasks_then_clears_on_switch()
    {
        var project = await board.SeedProjectAsync("tab-alpha");
        var other = await board.SeedProjectAsync("tab-beta");
        var seed = new ProjectSeed(board, project);
        var dev = await seed.JoinAsync("dev");
        var page = await board.NewPageAsync();
        await page.GotoAsync(project.AccessUrl + $"&p={other.Id}.{other.BoardToken}");
        await CheckAsync(page, project, 0);
        await (await page.Context.NewPageAsync()).BringToFrontAsync();
        var question = await seed.AskHumanAsync(dev, "Ready?", false);
        await CheckAsync(page, project, 1);
        var task = await seed.CreateTaskAsync("Ship", "dev");
        await seed.SetStatusAsync(dev, task.Id, TaskState.Blocked, "Waiting");
        await CheckAsync(page, project, 2);
        using var answer = await seed.AnswerAsHumanAsync(question.Id, "yes");
        answer.EnsureSuccessStatusCode();
        await CheckAsync(page, project, 1);
        await page.GetByTestId("project-switcher").SelectOptionAsync(other.Id);
        await CheckAsync(page, other, 0);
    }

    [Fact]
    public async Task Inaccessible_questions_and_revocation_clear_the_number_and_icon()
    {
        var project = await board.SeedProjectAsync("tab-link");
        var seed = new ProjectSeed(board, project);
        await seed.AskHumanAsync(await seed.JoinAsync("dev"), "Ready?", false);
        var page = await board.OpenBoardAsync(project);
        await CheckAsync(page, project, 1);
        await page.RouteAsync("**/questions/open", route => route.FulfillAsync(new() { Status = 503 }));
        await CheckAsync(page, project, 0);
        await page.UnrouteAsync("**/questions/open");
        await CheckAsync(page, project, 1);
        await page.RouteAsync("**/questions/open", route => route.FulfillAsync(new() { Status = 403 }));
        await CheckAsync(page, project, 0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Throttled_timers_keep_the_count_until_visibility_triggers_a_fresh_snapshot(bool hidden)
    {
        var project = await board.SeedProjectAsync(hidden ? "tab-hidden" : "tab-visible");
        var stub = new QuestionStub();
        stub.Set(QuestionStub.Question("one", permission: false));
        var page = await board.NewPageAsync();
        await stub.InstallAsync(page);
        await page.Clock.InstallAsync();
        await page.GotoAsync(project.AccessUrl);
        await CheckAsync(page, project, 1);
        await page.EvaluateAsync("""
            hidden => {
              window.titles = [];
              new MutationObserver(() => titles.push(document.title))
                .observe(document.querySelector('title'), { childList: true, subtree: true, characterData: true });
              Object.defineProperty(document, 'hidden', { configurable: true, value: hidden });
            }
            """, hidden);
        await page.RunAndWaitForResponseAsync(() => page.Clock.FastForwardAsync(60_000),
            response => response.Url.EndsWith("/questions/open", StringComparison.Ordinal));
        await CheckAsync(page, project, 1);
        Assert.Empty(await page.EvaluateAsync<string[]>("titles"));
        stub.Set();
        await page.EvaluateAsync("() => { delete document.hidden; document.dispatchEvent(new Event('visibilitychange')); }");
        await Expect(page).ToHaveTitleAsync($"{project.Name} · Agent Team board", new() { Timeout = 3000 });
    }
}
