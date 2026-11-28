using AgentTeam.Contracts;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace AgentTeam.Board.Tests;

/// <summary>US1: the kanban (contracts/board-ui.md "Card", spec FR-005–FR-007).</summary>
public sealed class KanbanTests(BoardFixture board) : IClassFixture<BoardFixture>
{
    private static readonly LocatorAssertionsToBeVisibleOptions Within3s = new() { Timeout = 3000 };

    [Fact]
    public async Task Every_task_is_in_its_status_column_with_number_title_and_assignee()
    {
        var project = await board.SeedProjectAsync("kanban-columns");
        var seed = new ProjectSeed(board, project);
        var dev = await seed.JoinAsync("dev-1");
        var todo = await seed.CreateTaskAsync("Write the parser");
        var doing = await seed.CreateTaskAsync("Login page");
        await seed.ClaimAsync(dev, doing.Id);
        var review = await seed.CreateTaskAsync("Review me", assignee: "dev-1");
        await seed.SetStatusAsync(dev, review.Id, TaskState.Doing);
        await seed.SetStatusAsync(dev, review.Id, TaskState.Review);
        var done = await seed.CreateTaskAsync("Done already", assignee: "dev-1");
        await seed.FinishAsync(dev, done.Id);
        var blocked = await seed.CreateTaskAsync("Stuck one", assignee: "dev-1");
        await seed.SetStatusAsync(dev, blocked.Id, TaskState.Blocked, "waiting for the API key");

        var page = await board.OpenBoardAsync(project);

        foreach (var status in new[] { "todo", "doing", "review", "blocked", "done" })
        {
            await Expect(page.GetByTestId($"column-{status}")).ToBeVisibleAsync();
        }
        await ExpectCardIn(page, "todo", todo.Number);
        await ExpectCardIn(page, "doing", doing.Number);
        await ExpectCardIn(page, "review", review.Number);
        await ExpectCardIn(page, "done", done.Number);
        await ExpectCardIn(page, "blocked", blocked.Number);

        var todoCard = page.GetByTestId($"card-{todo.Number}");
        await Expect(todoCard).ToContainTextAsync(todo.Number);
        await Expect(todoCard).ToContainTextAsync("Write the parser");
        await Expect(todoCard).ToContainTextAsync("unassigned");
        await Expect(page.GetByTestId($"card-{doing.Number}")).ToContainTextAsync("dev-1");
    }

    [Fact]
    public async Task A_blocked_card_shows_its_reason_and_only_blocked_cards_do()
    {
        var project = await board.SeedProjectAsync("kanban-blocked");
        var seed = new ProjectSeed(board, project);
        var dev = await seed.JoinAsync("dev-1");
        var blocked = await seed.CreateTaskAsync("Stuck one", assignee: "dev-1");
        await seed.SetStatusAsync(dev, blocked.Id, TaskState.Blocked, "waiting for the API key");
        var other = await seed.CreateTaskAsync("Fine one");

        var page = await board.OpenBoardAsync(project);

        await Expect(page.GetByTestId($"card-{blocked.Number}").GetByTestId("card-blocked")).ToHaveTextAsync(new System.Text.RegularExpressions.Regex("waiting for the API key"));
        await Expect(page.GetByTestId($"card-{other.Number}")).ToBeVisibleAsync();
        await Expect(page.GetByTestId($"card-{other.Number}").GetByTestId("card-blocked")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task A_card_lists_only_the_dependencies_that_are_not_done()
    {
        var project = await board.SeedProjectAsync("kanban-deps");
        var seed = new ProjectSeed(board, project);
        var dev = await seed.JoinAsync("dev-1");
        var open = await seed.CreateTaskAsync("Schema");
        var finished = await seed.CreateTaskAsync("Setup", assignee: "dev-1");
        await seed.FinishAsync(dev, finished.Id);
        var waiting = await seed.CreateTaskAsync("API", dependsOn: [open.Number, finished.Number]);

        var page = await board.OpenBoardAsync(project);

        var deps = page.GetByTestId($"card-{waiting.Number}").GetByTestId("card-deps");
        await Expect(deps).ToHaveTextAsync($"waits on {open.Number}");
        await Expect(page.GetByTestId($"card-{open.Number}").GetByTestId("card-deps")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task A_card_shows_how_long_the_task_has_been_in_its_status()
    {
        var project = await board.SeedProjectAsync("kanban-age");
        var seed = new ProjectSeed(board, project);
        var task = await seed.CreateTaskAsync("Old task");
        var page = await board.NewPageAsync();
        // The browser's clock runs 40 minutes ahead of the server: the task has been in todo for 40 minutes.
        await page.Clock.SetFixedTimeAsync(DateTime.UtcNow.AddMinutes(40).AddSeconds(20));

        await page.GotoAsync(project.AccessUrl);

        await Expect(page.GetByTestId($"card-{task.Number}").GetByTestId("card-age")).ToHaveTextAsync("40m");
    }

    [Fact]
    public async Task Claiming_a_task_moves_its_card_to_doing_within_3_seconds_without_reload()
    {
        var project = await board.SeedProjectAsync("kanban-live");
        var seed = new ProjectSeed(board, project);
        var dev = await seed.JoinAsync("dev-1");
        var task = await seed.CreateTaskAsync("Claim me");
        var page = await board.OpenBoardAsync(project);
        await ExpectCardIn(page, "todo", task.Number);
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");

        await seed.ClaimAsync(dev, task.Id);

        await Expect(page.GetByTestId("column-doing").GetByTestId($"card-{task.Number}")).ToBeVisibleAsync(Within3s);
        await Expect(page.GetByTestId($"card-{task.Number}")).ToContainTextAsync("dev-1");
        await Expect(page.GetByTestId("column-todo").GetByTestId($"card-{task.Number}")).ToHaveCountAsync(0);

        var created = await seed.CreateTaskAsync("Brand new");
        await Expect(page.GetByTestId("column-todo").GetByTestId($"card-{created.Number}")).ToBeVisibleAsync(Within3s);
    }

    [Fact]
    public async Task Filters_by_team_and_assignee_and_hide_done()
    {
        var project = await board.SeedProjectAsync("kanban-filters");
        var seed = new ProjectSeed(board, project);
        await seed.CreateTeamAsync("backend");
        var dev1 = await seed.JoinAsync("dev-1");
        await seed.JoinAsync("dev-2", team: "backend");
        var mine = await seed.CreateTaskAsync("Default team task", assignee: "dev-1");
        var backend = await seed.CreateTaskAsync("Backend task", assignee: "dev-2", team: "backend");
        var finished = await seed.CreateTaskAsync("Finished", assignee: "dev-1");
        await seed.FinishAsync(dev1, finished.Id);
        var page = await board.OpenBoardAsync(project);
        await Expect(page.GetByTestId($"card-{backend.Number}")).ToBeVisibleAsync();

        await page.GetByTestId("filter-team").SelectOptionAsync("backend");
        await Expect(page.GetByTestId($"card-{backend.Number}")).ToBeVisibleAsync();
        await Expect(page.GetByTestId($"card-{mine.Number}")).ToHaveCountAsync(0);

        await page.GetByTestId("filter-team").SelectOptionAsync("");
        await page.GetByTestId("filter-assignee").SelectOptionAsync("dev-1");
        await Expect(page.GetByTestId($"card-{mine.Number}")).ToBeVisibleAsync();
        await Expect(page.GetByTestId($"card-{finished.Number}")).ToBeVisibleAsync();
        await Expect(page.GetByTestId($"card-{backend.Number}")).ToHaveCountAsync(0);

        await page.GetByTestId("filter-hide-done").CheckAsync();
        await Expect(page.GetByTestId($"card-{finished.Number}")).ToHaveCountAsync(0);
        await Expect(page.GetByTestId($"card-{mine.Number}")).ToBeVisibleAsync();

        await page.GetByTestId("filter-hide-done").UncheckAsync();
        await page.GetByTestId("filter-assignee").SelectOptionAsync("");
        await Expect(page.GetByTestId($"card-{finished.Number}")).ToBeVisibleAsync();
        await Expect(page.GetByTestId($"card-{backend.Number}")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task A_card_shows_its_comment_count_only_when_commented_and_updates_live()
    {
        var project = await board.SeedProjectAsync("kanban-comments");
        var seed = new ProjectSeed(board, project);
        await seed.JoinAsync("dev-1");
        var commented = await seed.CreateTaskAsync("Discussed", assignee: "dev-1");
        var quiet = await seed.CreateTaskAsync("Quiet");
        await seed.CommentAsync(seed.Human, commented.Number, "first");
        await seed.CommentAsync(seed.Human, commented.Number, "second");
        var page = await board.OpenBoardAsync(project);

        await Expect(page.GetByTestId($"card-{commented.Number}").GetByTestId("card-comments")).ToHaveTextAsync("💬 2");
        await Expect(page.GetByTestId($"card-{quiet.Number}")).ToBeVisibleAsync();
        await Expect(page.GetByTestId($"card-{quiet.Number}").GetByTestId("card-comments")).ToHaveCountAsync(0);
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");

        await seed.CommentAsync(seed.Human, quiet.Number, "now with a remark");

        await Expect(page.GetByTestId($"card-{quiet.Number}").GetByTestId("card-comments")).ToHaveTextAsync("💬 1", new() { Timeout = 3000 });
    }

    [Fact]
    public async Task Hostile_task_titles_are_shown_as_text()
    {
        var project = await board.SeedProjectAsync("kanban-hostile");
        var seed = new ProjectSeed(board, project);
        const string title = "<img src=x onerror=alert(1)><b>bold</b>";
        var task = await seed.CreateTaskAsync(title);

        var page = await board.OpenBoardAsync(project);

        var card = page.GetByTestId($"card-{task.Number}");
        await Expect(card).ToContainTextAsync(title);
        await Expect(card.Locator("img, b")).ToHaveCountAsync(0);
    }

    private static Task ExpectCardIn(IPage page, string status, string number) =>
        Expect(page.GetByTestId($"column-{status}").GetByTestId($"card-{number}")).ToBeVisibleAsync();
}
