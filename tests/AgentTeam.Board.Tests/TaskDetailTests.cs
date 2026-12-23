using AgentTeam.Contracts;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace AgentTeam.Board.Tests;

/// <summary>US5: the task detail drawer (contracts/board-ui.md "Task detail", spec FR-020–FR-024).</summary>
public sealed class TaskDetailTests(BoardFixture board) : IClassFixture<BoardFixture>
{
    private static readonly LocatorAssertionsToBeVisibleOptions Within3s = new() { Timeout = 3000 };

    [Fact]
    public async Task Clicking_a_card_opens_its_story_description_history_messages_and_comments()
    {
        var project = await board.SeedProjectAsync("detail-story");
        var seed = new ProjectSeed(board, project);
        var dev = await seed.JoinAsync("dev-1");
        await seed.JoinAsync("tester", Roles.Tester);
        var dependency = await seed.CreateTaskAsync("Schema");
        var task = await seed.CreateTaskAsync("Login page", description: "Email + password.\nRemember me.", dependsOn: [dependency.Number]);
        await seed.ClaimAsync(dev, task.Id);
        await seed.SetStatusAsync(dev, task.Id, TaskState.Blocked, "no API key");
        await seed.SetStatusAsync(dev, task.Id, TaskState.Doing);
        await seed.SetStatusAsync(dev, task.Id, TaskState.Review);
        var handoff = await seed.SendAsync(dev, ["tester"], MessageType.Handoff, "login ready for test",
            refs: [new RefDto { Kind = RefKind.Task, Value = task.Number }]);
        var unrelated = await seed.SendAsync(dev, ["tester"], MessageType.Info, "unrelated");
        await seed.CommentAsync(dev, task.Number, "please check the empty email case");
        var page = await board.OpenBoardAsync(project);
        var detail = page.GetByTestId("task-detail");
        await Expect(detail).ToBeHiddenAsync();

        await page.GetByTestId($"card-{task.Number}").ClickAsync();

        await Expect(detail).ToBeVisibleAsync();
        await Expect(detail).ToContainTextAsync(task.Number);
        await Expect(detail).ToContainTextAsync("Login page");
        Assert.Equal("Email + password.\nRemember me.", await detail.GetByTestId("detail-description").InnerTextAsync());
        await Expect(detail.GetByTestId("detail-assignee")).ToHaveTextAsync("dev-1");
        await Expect(detail.GetByTestId("detail-deps")).ToContainTextAsync(dependency.Number);

        var history = detail.GetByTestId("task-history").GetByTestId("history-entry");
        await Expect(history).ToHaveCountAsync(5);
        await Expect(history.Nth(0)).ToContainTextAsync("todo");
        await Expect(history.Nth(1)).ToContainTextAsync("doing");
        await Expect(history.Nth(1)).ToContainTextAsync("dev-1");
        await Expect(history.Nth(2)).ToContainTextAsync("blocked");
        await Expect(history.Nth(2)).ToContainTextAsync("no API key");
        await Expect(history.Nth(4)).ToContainTextAsync("review");
        await Expect(history.Nth(4).GetByTestId("history-at")).Not.ToBeEmptyAsync();

        var messages = detail.GetByTestId("task-messages");
        await Expect(messages.GetByTestId($"msg-{handoff.Id}")).ToBeVisibleAsync();
        await Expect(messages.GetByTestId($"msg-{unrelated.Id}")).ToHaveCountAsync(0);

        await Expect(detail.GetByTestId("task-comments")).ToContainTextAsync("please check the empty email case");
        await Expect(detail.GetByTestId("task-comments")).ToContainTextAsync("dev-1");

        await detail.GetByTestId("detail-close").ClickAsync();
        await Expect(detail).ToBeHiddenAsync();
    }

    [Fact]
    public async Task A_comment_from_the_page_is_listed_and_delivered_to_the_assignee()
    {
        var project = await board.SeedProjectAsync("detail-comment", write: true);
        var seed = new ProjectSeed(board, project);
        var dev = await seed.JoinAsync("dev-1");
        var task = await seed.CreateTaskAsync("Login page");
        await seed.ClaimAsync(dev, task.Id);
        var page = await board.OpenBoardAsync(project);
        await page.GetByTestId($"card-{task.Number}").ClickAsync();
        var detail = page.GetByTestId("task-detail");

        await detail.GetByTestId("comment-input").FillAsync("please also cover the empty ISBN case");
        await detail.GetByTestId("comment-send").ClickAsync();

        await Expect(detail.GetByTestId("task-comments")).ToContainTextAsync("please also cover the empty ISBN case");
        await Expect(detail.GetByTestId("task-comments")).ToContainTextAsync("human");
        await Expect(detail.GetByTestId("comment-input")).ToHaveValueAsync("");
        await Expect(detail.GetByTestId("comment-error")).ToBeHiddenAsync();
        var inbox = await seed.InboxAsync(dev);
        var delivered = Assert.Single(inbox, m => m.Type == MessageType.Comment);
        Assert.Contains("please also cover the empty ISBN case", delivered.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_server_error_is_shown_inline_and_the_text_is_kept()
    {
        var project = await board.SeedProjectAsync("detail-error", write: true);
        var seed = new ProjectSeed(board, project);
        var task = await seed.CreateTaskAsync("Login page");
        var page = await board.OpenBoardAsync(project);
        await page.GetByTestId($"card-{task.Number}").ClickAsync();
        var detail = page.GetByTestId("task-detail");
        var tooLarge = new string('x', 70 * 1024);

        await detail.GetByTestId("comment-input").FillAsync(tooLarge);
        await detail.GetByTestId("comment-send").ClickAsync();

        await Expect(detail.GetByTestId("comment-error")).ToBeVisibleAsync();
        await Expect(detail.GetByTestId("comment-error")).ToContainTextAsync("64 KB");
        await Expect(detail.GetByTestId("comment-input")).ToHaveValueAsync(tooLarge);
        await Expect(detail.GetByTestId("task-comments").GetByTestId("comment")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task New_comments_and_status_changes_arrive_live_while_the_detail_is_open()
    {
        var project = await board.SeedProjectAsync("detail-live");
        var seed = new ProjectSeed(board, project);
        var dev = await seed.JoinAsync("dev-1");
        var task = await seed.CreateTaskAsync("Login page", assignee: "dev-1");
        var page = await board.OpenBoardAsync(project);
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
        await page.GetByTestId($"card-{task.Number}").ClickAsync();
        var detail = page.GetByTestId("task-detail");
        await Expect(detail.GetByTestId("task-history").GetByTestId("history-entry")).ToHaveCountAsync(1);

        await seed.CommentAsync(dev, task.Number, "started, ETA one hour");
        await seed.SetStatusAsync(dev, task.Id, TaskState.Doing);

        await Expect(detail.GetByTestId("task-comments").GetByText("started, ETA one hour")).ToBeVisibleAsync(Within3s);
        await Expect(detail.GetByTestId("task-history").GetByTestId("history-entry")).ToHaveCountAsync(2, new() { Timeout = 3000 });
    }

    [Fact]
    public async Task Escape_closes_the_detail()
    {
        var project = await board.SeedProjectAsync("detail-escape");
        var seed = new ProjectSeed(board, project);
        var task = await seed.CreateTaskAsync("Login page");
        var page = await board.OpenBoardAsync(project);
        await page.GetByTestId($"card-{task.Number}").ClickAsync();
        await Expect(page.GetByTestId("task-detail")).ToBeVisibleAsync();

        await page.Keyboard.PressAsync("Escape");

        await Expect(page.GetByTestId("task-detail")).ToBeHiddenAsync();
    }
}
