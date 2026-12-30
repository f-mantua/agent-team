using AgentTeam.Contracts;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace AgentTeam.Board.Tests;

public sealed class AttentionTests(BoardFixture board) : IClassFixture<BoardFixture>
{
    static ILocator Count(IPage page) => page.GetByTestId("nav-attention-count");
    static ILocator Entry(IPage page, string id) => page.GetByTestId("attention-" + id);

    static async Task ShowAsync(IPage page)
    {
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
        await Expect(page.GetByTestId("nav-attention")).ToBeVisibleAsync();
        await page.GetByTestId("nav-attention").PressAsync("Enter");
        await Expect(page.GetByTestId("attention")).ToBeVisibleAsync();
    }

    [Theory]
    [InlineData(true, ColorScheme.Dark)]
    [InlineData(false, ColorScheme.Light)]
    public async Task Urgent_permissions_then_oldest_questions_then_blocked_tasks_lead_to_existing_controls(bool answer, ColorScheme scheme)
    {
        var project = await board.SeedProjectAsync("attention-" + scheme);
        var seed = new ProjectSeed(board, project);
        var dev = await seed.JoinAsync("dev-1");
        var task = await seed.CreateTaskAsync("Ship", "dev-1");
        await seed.SetStatusAsync(dev, task.Id, TaskState.Blocked, "Missing " + new string('x', 90));
        var older = await seed.AskHumanAsync(dev, "First", false);
        var later = await seed.AskHumanAsync(dev, "Next", false);
        var slow = await seed.AskHumanAsync(dev, "Long window");
        var urgent = await seed.AskHumanAsync(dev, "Quick", expiresIn: TimeSpan.FromSeconds(80));
        var page = await board.NewPageAsync();
        await page.SetViewportSizeAsync(360, 740);
        await page.EmulateMediaAsync(new() { ColorScheme = scheme });
        await page.GotoAsync(answer ? (await seed.AnswerAccessAsync()).Url : project.AccessUrl);
        await ShowAsync(page);
        Assert.EndsWith("/attention", page.Url);
        await Expect(Count(page)).ToHaveTextAsync("5");
        var rows = page.GetByTestId("attention").GetByRole(AriaRole.Button);
        await Expect(rows).ToHaveCountAsync(5);
        Assert.Equal(new[] { urgent.Id, slow.Id, older.Id, later.Id, task.Id }.Select(id => "attention-" + id),
            await rows.EvaluateAllAsync<string[]>("rows => rows.map(r => r.dataset.testid)"));
        await Expect(rows.First).ToContainTextAsync("left");
        await Expect(rows.Last).ToContainTextAsync("Missing");
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
        await rows.First.PressAsync("Enter");
        var target = page.GetByTestId("question-" + urgent.Id);
        await Expect(target.GetByTestId(answer ? "q-yes" : "q-command-yes")).ToBeVisibleAsync();
        Assert.True(await target.EvaluateAsync<bool>("e => e.contains(document.activeElement)"));
        if (answer)
        {
            await target.GetByTestId("q-yes").ClickAsync();
            await Expect(Count(page)).ToHaveTextAsync("4");
        }
        else await Expect(target.GetByTestId("q-yes")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Unblocking_removes_the_task_and_clears_the_count()
    {
        var project = await board.SeedProjectAsync("attention-write", write: true);
        var seed = new ProjectSeed(board, project);
        var dev = await seed.JoinAsync("dev-1");
        var task = await seed.CreateTaskAsync("Release", "dev-1");
        var page = await board.OpenBoardAsync(project);
        await ShowAsync(page);
        await seed.SetStatusAsync(dev, task.Id, TaskState.Blocked, "Waiting");
        await Entry(page, task.Id).ClickAsync();
        await Expect(page.GetByTestId("detail-title")).ToContainTextAsync("Release");
        await Expect(page.GetByTestId("move")).ToBeEnabledAsync();
        await page.GetByTestId("detail-close").ClickAsync();
        await seed.SetStatusAsync(dev, task.Id, TaskState.Todo);
        await Expect(Entry(page, task.Id)).ToHaveCountAsync(0);
        await Expect(Count(page)).ToBeHiddenAsync();
        await Expect(page.GetByTestId("attention-empty")).ToContainTextAsync("Nothing is waiting");
    }

    [Fact]
    public async Task Stale_questions_keep_the_last_list_and_warn_until_the_next_success()
    {
        var project = await board.SeedProjectAsync("attention-stale");
        var page = await board.NewPageAsync();
        var stub = new QuestionStub();
        stub.Set(QuestionStub.Question("q1", permission: false));
        await stub.InstallAsync(page);
        await page.GotoAsync(project.AccessUrl);
        await ShowAsync(page);
        await Expect(Entry(page, "q1")).ToBeVisibleAsync();
        Task Fail(IRoute route) => route.FulfillAsync(new() { Status = 503 });
        await page.RouteAsync("**/questions/open", Fail);
        var warning = page.GetByTestId("attention-stale");
        await Expect(warning).ToContainTextAsync("out of date", new() { Timeout = 9000 });
        await Expect(Entry(page, "q1")).ToBeVisibleAsync();
        await page.UnrouteAsync("**/questions/open", Fail);
        await Expect(warning).ToBeHiddenAsync(new() { Timeout = 9000 });
    }

    static Task ApprovalAsync(IPage page, DateTimeOffset until) =>
        page.RouteAsync("**/permissions?open=true*", route => route.FulfillAsync(new()
        {
            Json = new[] { new {
                id = "p1", agent = "dev", state = "undo", tool = "Bash", request = "make", undoUntil = until,
                answers = new[] { new { by = "alice", reason = "checked", verdict = "approve", at = DateTimeOffset.UtcNow } }
            } }
        }));

    [Fact]
    public async Task Requests_and_optional_windows_share_deadline_order_with_required_answers_first_on_ties()
    {
        var project = await board.SeedProjectAsync("attention-order");
        var page = await board.NewPageAsync();
        var deadline = DateTimeOffset.UtcNow.AddMinutes(2);
        var stub = new QuestionStub();
        stub.Set(QuestionStub.Question("later", expiresAt: deadline.AddMinutes(1)),
            QuestionStub.Question("tie", expiresAt: deadline),
            QuestionStub.Question("first", expiresAt: deadline.AddMinutes(-1)));
        await stub.InstallAsync(page);
        await ApprovalAsync(page, deadline);
        await page.GotoAsync((await new ProjectSeed(board, project).AnswerAccessAsync()).Url);
        await ShowAsync(page);
        var rows = page.GetByTestId("attention").GetByRole(AriaRole.Button);
        await Expect(rows).ToHaveCountAsync(4);
        await Expect(Count(page)).ToHaveTextAsync("3");
        Assert.Equal(["attention-first", "attention-tie", "attention-p1", "attention-later"],
            await rows.EvaluateAllAsync<string[]>("rows => rows.map(r => r.dataset.testid)"));
        await Expect(Entry(page, "p1")).ToContainTextAsync("You can still block it");
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Block", Exact = true })).ToHaveCountAsync(1);
    }

    [Fact]
    public async Task Optional_approvals_link_to_the_panel_and_expire_without_increasing_the_count()
    {
        var project = await board.SeedProjectAsync("attention-approval");
        var page = await board.NewPageAsync();
        await page.Clock.InstallAsync();
        await ApprovalAsync(page, DateTimeOffset.UtcNow.AddSeconds(30));
        await page.GotoAsync(project.AccessUrl);
        await ShowAsync(page);
        var row = Entry(page, "p1");
        await Expect(row).ToContainTextAsync("alice");
        await Expect(row).ToContainTextAsync("left");
        await Expect(Count(page)).ToBeHiddenAsync();
        await Expect(page.GetByTestId("attention-empty")).ToBeHiddenAsync();
        await row.PressAsync("Enter");
        await Expect(page.GetByTestId("undo-p1")).ToBeFocusedAsync();
        await page.Clock.FastForwardAsync(32000);
        await Expect(row).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Expiry_removes_permissions_even_if_the_snapshot_still_lists_them()
    {
        var project = await board.SeedProjectAsync("attention-expiry");
        var page = await board.NewPageAsync();
        await page.Clock.InstallAsync();
        var stub = new QuestionStub();
        stub.Set(QuestionStub.Question("short", expiresAt: DateTimeOffset.UtcNow.AddSeconds(40)));
        await stub.InstallAsync(page);
        await page.GotoAsync(project.AccessUrl);
        await ShowAsync(page);
        await Expect(Count(page)).ToHaveTextAsync("1");
        await page.Clock.FastForwardAsync(45000);
        await Expect(Entry(page, "short")).ToHaveCountAsync(0);
        await Expect(Count(page)).ToBeHiddenAsync();
    }

    [Fact]
    public async Task Switching_projects_clears_the_list_and_a_disconnect_warns_in_the_view()
    {
        var first = await board.SeedProjectAsync("attention-alpha");
        var second = await board.SeedProjectAsync("attention-beta");
        var seed = new ProjectSeed(board, first);
        var question = await seed.AskHumanAsync(await seed.JoinAsync("dev-1"), "Only in alpha", false);
        var page = await board.NewPageAsync();
        await page.GotoAsync(first.AccessUrl + $"&p={second.Id}.{second.BoardToken}");
        await ShowAsync(page);
        await Expect(Entry(page, question.Id)).ToBeVisibleAsync();
        await page.GetByTestId("project-switcher").SelectOptionAsync(second.Id);
        await Expect(Entry(page, question.Id)).ToHaveCountAsync(0);
        await Expect(page.GetByTestId("attention-empty")).ToBeVisibleAsync();
        await board.StopServerAsync();
        try
        {
            await Expect(page.GetByTestId("attention-stale")).ToBeVisibleAsync();
        }
        finally
        {
            await board.StartServerAsync();
        }
    }
}
