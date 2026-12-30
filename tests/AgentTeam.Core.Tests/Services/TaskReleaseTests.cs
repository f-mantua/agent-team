using AgentTeam.Contracts;
using AgentTeam.TestSupport;

namespace AgentTeam.Core.Tests.Services;

/// <summary>When the mark Released counts (specs/011-task-pull-requests/data-model.md Task).</summary>
public class TaskReleaseTests
{
    private static async Task<Team1> TeamWithTaskAsync(params TaskState[] moves)
    {
        var t = await Team1.CreateAsync(("tl", "lead", "default"), ("dev-1", "dev", "default"));
        await t.Core.Tasks.CreateAsync(t["tl"], new CreateTaskRequest { Title = "Login", Assignee = "dev-1" });
        foreach (var to in moves)
        {
            await MoveAsync(t, to);
        }
        return t;
    }

    private static Task<Team1> TeamWithDoneTaskAsync() => TeamWithTaskAsync(TaskState.Doing, TaskState.Review, TaskState.Done);

    private static Task<TaskDto> MoveAsync(Team1 t, TaskState to)
    {
        t.H.Time.Advance(TimeSpan.FromMinutes(1));
        return t.Core.Tasks.UpdateStatusAsync(t["dev-1"], "T-1", new UpdateTaskStatusRequest { Status = to });
    }

    private static async Task<DateTimeOffset?> ShownAsync(Team1 t) => (await t.Core.Tasks.GetAsync(t["tl"], "T-1")).ReleasedAt;

    [Fact]
    public async Task A_released_task_is_in_done_and_says_when_everywhere()
    {
        var t = await TeamWithDoneTaskAsync();
        var at = t.H.Time.GetUtcNow().AddMinutes(5);

        await t.H.Store.MarkReleasedAsync(t.ProjectId, 1, at);

        TaskDto[] shown =
        [
            await t.Core.Tasks.GetAsync(t["dev-1"], "T-1"),
            Assert.Single(await t.Core.Tasks.ListAsync(t["dev-1"], TaskState.Done)),
            Assert.Single((await t.Core.WebBoard.GetViewAsync(t["human"])).Tasks),
        ];
        Assert.All(shown, task => Assert.Equal((TaskState.Done, at), (task.Status, task.ReleasedAt)));
    }

    [Fact]
    public async Task A_task_nobody_released_has_no_mark()
    {
        Assert.Null(await ShownAsync(await TeamWithDoneTaskAsync()));
    }

    [Fact]
    public async Task Reopening_removes_the_mark_for_good()
    {
        var t = await TeamWithDoneTaskAsync();
        // Later than every move below: only removing it can make it disappear.
        await t.H.Store.MarkReleasedAsync(t.ProjectId, 1, t.H.Time.GetUtcNow().AddDays(1));

        var reopened = await MoveAsync(t, TaskState.Todo);
        await MoveAsync(t, TaskState.Doing);
        await MoveAsync(t, TaskState.Review);
        var doneAgain = await MoveAsync(t, TaskState.Done);

        Assert.Null(reopened.ReleasedAt);
        Assert.Null(doneAgain.ReleasedAt);
        Assert.Null(await ShownAsync(t));
    }

    [Fact]
    public async Task Assigning_a_released_task_keeps_the_mark()
    {
        var t = await TeamWithDoneTaskAsync();
        var at = t.H.Time.GetUtcNow();
        await t.H.Store.MarkReleasedAsync(t.ProjectId, 1, at);
        t.H.Time.Advance(TimeSpan.FromMinutes(1));

        var assigned = await t.Core.Tasks.AssignAsync(t["dev-1"], "T-1", "tl");

        Assert.Equal(at, assigned.ReleasedAt);
        Assert.Equal(at, await ShownAsync(t));
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public async Task A_mark_older_than_the_last_change_of_state_does_not_count(int ticksAfterDone, bool counts)
    {
        // An older server reopens and finishes a task without removing a mark it does not know.
        var t = await TeamWithDoneTaskAsync();
        var at = t.H.Time.GetUtcNow().AddTicks(ticksAfterDone);

        await t.H.Store.MarkReleasedAsync(t.ProjectId, 1, at);

        Assert.Equal(counts ? at : null, await ShownAsync(t));
    }

    [Fact]
    public async Task A_mark_left_on_a_task_that_is_not_in_done_does_not_count()
    {
        var t = await TeamWithTaskAsync(TaskState.Doing);

        await t.H.Store.MarkReleasedAsync(t.ProjectId, 1, t.H.Time.GetUtcNow().AddDays(1));

        Assert.Null(await ShownAsync(t));
    }
}
