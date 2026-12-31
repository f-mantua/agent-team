using AgentTeam.Contracts;
using AgentTeam.Core.Domain;
using static AgentTeam.TestSupport.PullRequestStates;

namespace AgentTeam.Core.Tests.Services;

/// <summary>Linking pull requests to tasks and removing them (specs/011-task-pull-requests FR-001 to FR-006).</summary>
public class PullRequestLinkTests
{
    private static async Task<Team1> TeamWithTasksAsync(int tasks = 2)
    {
        var t = await Team1.CreateAsync(("tl", "lead", "default"), ("dev-1", "dev", "default"));
        for (var i = 1; i <= tasks; i++)
        {
            await t.Core.Tasks.CreateAsync(t["tl"], new CreateTaskRequest { Title = "Task " + i });
        }
        return t;
    }

    private static PullRequestLinkRequest Request(string url, params string[] tasks) => new() { Url = url, Tasks = tasks };

    private static Task<LinkedPullRequestDto> LinkAsync(Team1 t, int number, params string[] tasks) =>
        t.Core.PullRequests.LinkAsync(t["dev-1"], Request(UrlOf(number), tasks));

    private static Task<LinkedPullRequestDto> UnlinkAsync(Team1 t, int number, params string[] tasks) =>
        t.Core.PullRequests.UnlinkAsync(t["dev-1"], Request(UrlOf(number), tasks));

    private static Task<TaskDto> TaskAsync(Team1 t, string number) => t.Core.Tasks.GetAsync(t["tl"], number);

    private static async Task<IReadOnlyList<EventDto>> UpdatesAsync(Team1 t) =>
        [.. (await t.Core.Events.ListAsync(t.ProjectId, null, 1000)).Where(e => e.Kind == EventKinds.TaskUpdated)];

    private static async Task<TeamException> RefusedAsync(string code, Func<Task> act)
    {
        var error = await Assert.ThrowsAsync<TeamException>(act);
        Assert.Equal(code, error.Code);
        return error;
    }

    [Fact]
    public async Task One_pull_request_is_linked_to_several_tasks()
    {
        var t = await TeamWithTasksAsync();

        var linked = await LinkAsync(t, 51, "T-1", "2");

        Assert.Equal((UrlOf(51), "o/r", 51, PullRequestState.Unchecked), (linked.Url, linked.Repository, linked.Number, linked.State));
        Assert.Equal([("T-1", "Task 1", TaskState.Todo), ("T-2", "Task 2", TaskState.Todo)],
            linked.Tasks.Select(x => (x.Number, x.Title, x.Status)));
        Assert.Equal(linked.Id, Assert.Single((await TaskAsync(t, "T-2")).PullRequests!).Id);
    }

    [Fact]
    public async Task Another_form_of_the_same_address_is_the_same_pull_request()
    {
        var t = await TeamWithTasksAsync();
        var first = await LinkAsync(t, 51, "T-1");

        var second = await t.Core.PullRequests.LinkAsync(t["tl"], Request("https://github.com/O/R/pull/51/files", "T-2"));

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(["T-1", "T-2"], second.Tasks.Select(x => x.Number));
        Assert.Single((await t.Core.PullRequests.ListAsync(t["tl"])).PullRequests);
    }

    [Fact]
    public async Task Linking_and_removing_are_in_the_history_and_change_nothing_else()
    {
        var t = await TeamWithTasksAsync();
        await t.Core.Tasks.ClaimAsync(t["dev-1"], "T-1");
        var before = await TaskAsync(t, "T-1");
        t.H.Time.Advance(TimeSpan.FromMinutes(1));
        var linkedAt = t.H.Time.GetUtcNow();
        await LinkAsync(t, 51, "T-1");
        t.H.Time.Advance(TimeSpan.FromMinutes(1));
        await UnlinkAsync(t, 51, "T-1");

        var after = await TaskAsync(t, "T-1");

        Assert.Equal(
            [
                (linkedAt, "dev-1", TaskState.Doing, TaskState.Doing, "dev-1", "linked PR " + UrlOf(51)),
                (linkedAt.AddMinutes(1), "dev-1", TaskState.Doing, TaskState.Doing, "dev-1", "removed PR " + UrlOf(51)),
            ],
            after.History!.Skip(before.History!.Count).Select(h => (h.At, h.Actor, h.FromStatus!.Value, h.ToStatus, h.Assignee!, h.Reason!)));
        Assert.Equal((before.Status, before.Version, before.StatusChangedAt), (after.Status, after.Version, after.StatusChangedAt));
    }

    [Fact]
    public async Task Each_changed_task_is_announced_and_nobody_gets_a_message()
    {
        var t = await TeamWithTasksAsync();
        var before = (await UpdatesAsync(t)).Count;

        await LinkAsync(t, 51, "T-1", "T-2");

        Assert.Equal(["T-1", "T-2"], (await UpdatesAsync(t)).Skip(before).Select(e => e.Data!["number"]!.ToString()));
        Assert.DoesNotContain(await t.Core.Events.ListAsync(t.ProjectId, null, 1000), e => e.Kind == EventKinds.MessageSent);
    }

    [Fact]
    public async Task Repeating_a_link_or_a_removal_leaves_no_trace()
    {
        var t = await TeamWithTasksAsync();
        await LinkAsync(t, 51, "T-1");
        await LinkAsync(t, 51, "T-1", "1");
        await UnlinkAsync(t, 51, "T-2");
        Assert.Equal(2, (await TaskAsync(t, "T-1")).History!.Count);
        Assert.Single((await TaskAsync(t, "T-2")).History!);

        await UnlinkAsync(t, 51, "T-1");
        await UnlinkAsync(t, 51, "T-1");

        Assert.Equal(3, (await TaskAsync(t, "T-1")).History!.Count);
        Assert.Equal(2, (await UpdatesAsync(t)).Count);
    }

    [Fact]
    public async Task A_removed_pull_request_leaves_the_task_and_the_list()
    {
        var t = await TeamWithTasksAsync();
        await LinkAsync(t, 51, "T-1", "T-2");

        Assert.Equal(["T-2"], (await UnlinkAsync(t, 51, "T-1")).Tasks.Select(x => x.Number));
        Assert.Null((await TaskAsync(t, "T-1")).PullRequests);
        Assert.Empty((await UnlinkAsync(t, 51, "T-2")).Tasks);
        Assert.Empty((await t.Core.PullRequests.ListAsync(t["tl"])).PullRequests);
    }

    [Theory]
    [InlineData("T-99")]
    [InlineData("")]
    [InlineData(null)]
    public async Task One_unknown_task_stops_the_whole_request(string? unknown)
    {
        var t = await TeamWithTasksAsync();

        await RefusedAsync(ErrorCodes.TaskNotFound, () => LinkAsync(t, 51, "T-1", unknown!));

        Assert.Empty((await t.Core.PullRequests.ListAsync(t["tl"])).PullRequests);
        Assert.Single((await TaskAsync(t, "T-1")).History!);
        Assert.Empty(await UpdatesAsync(t));
    }

    [Fact]
    public async Task A_task_has_at_most_20_pull_requests()
    {
        var t = await TeamWithTasksAsync();
        for (var number = 1; number <= 20; number++)
        {
            await LinkAsync(t, number, "T-1");
        }

        var error = await RefusedAsync(ErrorCodes.TooManyPullRequests, () => LinkAsync(t, 21, "T-2", "T-1"));

        Assert.Equal("T-1", error.Details!["task"]!.ToString());
        Assert.Null((await TaskAsync(t, "T-2")).PullRequests);
        await LinkAsync(t, 20, "T-1", "T-2");
    }

    [Fact]
    public async Task A_request_names_1_to_50_tasks()
    {
        var t = await TeamWithTasksAsync(50);
        string[] all = [.. Enumerable.Range(1, 50).Select(i => "T-" + i)];

        foreach (var tasks in new string[][] { [], [.. all, "T-1"] })
        {
            var error = await RefusedAsync(ErrorCodes.ValidationError, () => LinkAsync(t, 51, tasks));
            Assert.Equal("tasks", error.Details!["field"]!.ToString());
        }

        Assert.Equal(50, (await LinkAsync(t, 51, all)).Tasks.Count);
    }

    [Fact]
    public async Task An_address_that_was_never_linked_cannot_be_removed()
    {
        var t = await TeamWithTasksAsync();

        var error = await RefusedAsync(ErrorCodes.ValidationError, () => UnlinkAsync(t, 51, "T-1"));

        Assert.Equal("url", error.Details!["field"]!.ToString());
    }

    [Fact]
    public async Task A_task_without_a_link_has_no_pull_request_fields()
    {
        var t = await TeamWithTasksAsync();
        await LinkAsync(t, 51, "T-1");

        var tasks = await t.Core.Tasks.ListAsync(t["tl"]);

        Assert.Equal((null, null), (tasks[1].PullRequests, tasks[1].MergeStatus));
        Assert.NotNull(tasks[0].PullRequests);
    }

    [Fact]
    public async Task Every_answer_about_a_task_has_its_pull_requests()
    {
        var t = await TeamWithTasksAsync();
        await LinkAsync(t, 51, "T-1");

        TaskDto[] answers =
        [
            await t.Core.Tasks.ClaimAsync(t["dev-1"], "T-1"),
            await t.Core.Tasks.AssignAsync(t["dev-1"], "T-1", "tl"),
            await t.Core.Tasks.UpdateStatusAsync(t["tl"], "T-1", new UpdateTaskStatusRequest { Status = TaskState.Review }),
            (await t.Core.Tasks.ListAsync(t["tl"]))[0],
            (await t.Core.WebBoard.GetViewAsync(t["human"])).Tasks[0],
        ];

        Assert.All(answers, a => Assert.Equal(51, Assert.Single(a.PullRequests!).Number));
    }
}
