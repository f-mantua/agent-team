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
}
