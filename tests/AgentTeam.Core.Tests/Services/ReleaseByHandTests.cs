using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests.Services;

/// <summary>Marking tasks in done as Released by hand (specs/011-task-pull-requests FR-025).</summary>
public class ReleaseByHandTests
{
    /// <summary>One task for each state given: T-1, T-2, …</summary>
    private static async Task<Team1> TeamAsync(params TaskState[] states)
    {
        var t = await Team1.CreateAsync(("tl", "lead", "default"), ("dev-1", "dev", "default"));
        foreach (var state in states)
        {
            await t.AddTaskAsync("tl", state);
        }
        t.H.Time.Advance(TimeSpan.FromMinutes(1));
        return t;
    }

    private static Task<IReadOnlyList<TaskDto>> ReleaseAsync(Team1 t, params string[] tasks) =>
        t.Core.Releases.ReleaseAsync(t["dev-1"], new ReleaseTasksRequest { Tasks = tasks });

    private static Task<TaskDto> TaskAsync(Team1 t, int number) => t.Core.Tasks.GetAsync(t["tl"], "T-" + number);

    [Fact]
    public async Task Several_tasks_in_done_are_released_at_once()
    {
        var t = await TeamAsync(TaskState.Done, TaskState.Done);
        var at = t.H.Time.GetUtcNow();
        var kinds = await t.EventKindsAsync();

        var released = await ReleaseAsync(t, "T-1", "2");

        Assert.Equal([("T-1", TaskState.Done, at), ("T-2", TaskState.Done, (DateTimeOffset?)at)],
            released.Select(x => (x.Number, x.Status, x.ReleasedAt)));
        var last = (await TaskAsync(t, 2)).History![^1];
        Assert.Equal((at, "dev-1", TaskState.Done, TaskState.Done, "released by hand"), (last.At, last.Actor, last.FromStatus, last.ToStatus, last.Reason));
        // Each task is announced, and nobody gets a message.
        Assert.Equal([EventKinds.TaskUpdated, EventKinds.TaskUpdated], (await t.EventKindsAsync()).Skip(kinds.Count));
    }

    [Fact]
    public async Task Releasing_again_keeps_the_first_mark_and_leaves_no_trace()
    {
        var t = await TeamAsync(TaskState.Done);
        var first = Assert.Single(await ReleaseAsync(t, "T-1"));
        var before = await TaskAsync(t, 1);
        t.H.Time.Advance(TimeSpan.FromMinutes(1));

        var second = Assert.Single(await ReleaseAsync(t, "T-1", "T-1"));

        var after = await TaskAsync(t, 1);
        Assert.Equal(first.ReleasedAt, second.ReleasedAt);
        Assert.Equal((before.Version, before.History!.Count), (after.Version, after.History!.Count));
    }

    [Theory]
    [InlineData(TaskState.Todo)]
    [InlineData(TaskState.Doing)]
    [InlineData(TaskState.Review)]
    public async Task A_task_that_is_not_in_done_stops_the_whole_request(TaskState state)
    {
        var t = await TeamAsync(TaskState.Done, state);

        var error = await Assert.ThrowsAsync<TeamException>(() => ReleaseAsync(t, "T-1", "T-2"));

        Assert.Equal((ErrorCodes.InvalidTransition, "T-2"), (error.Code, error.Details!["task"]!.ToString()));
        Assert.Null((await TaskAsync(t, 1)).ReleasedAt);
        Assert.Null((await TaskAsync(t, 2)).ReleasedAt);
    }

    [Theory]
    [InlineData(ErrorCodes.TaskNotFound, "T-1", "T-9")]
    [InlineData(ErrorCodes.ValidationError)]
    public async Task Wrong_tasks_are_refused(string code, params string[] tasks)
    {
        var t = await TeamAsync(TaskState.Done);

        Assert.Equal(code, (await Assert.ThrowsAsync<TeamException>(() => ReleaseAsync(t, tasks))).Code);

        Assert.Null((await TaskAsync(t, 1)).ReleasedAt);
    }

    [Fact]
    public async Task A_task_reopened_and_finished_again_can_be_released_again()
    {
        var t = await TeamAsync(TaskState.Done);
        await ReleaseAsync(t, "T-1");
        foreach (var to in new[] { TaskState.Todo, TaskState.Doing, TaskState.Review, TaskState.Done })
        {
            await t.MoveAsync("tl", "T-1", to);
            Assert.Null((await TaskAsync(t, 1)).ReleasedAt);
        }

        Assert.NotNull(Assert.Single(await ReleaseAsync(t, "T-1")).ReleasedAt);
    }

    [Fact]
    public async Task A_clock_that_steps_back_does_not_hide_the_mark()
    {
        var t = await TeamAsync(TaskState.Done);
        // The task was finished by a clock that was ahead.
        var done = t.H.Time.GetUtcNow().AddMinutes(10);
        await t.H.Store.WriteAsync(async s =>
        {
            var task = (await s.Tasks.ListAsync(t.ProjectId, new()))[0];
            await s.Tasks.AddHistoryAsync(new TaskHistoryEntry(t.ProjectId, task.Id, done, "tl", TaskState.Review, TaskState.Done, null, null));
            return true;
        });

        Assert.Equal(done, Assert.Single(await ReleaseAsync(t, "T-1")).ReleasedAt);
    }

    [Fact]
    public async Task The_mark_counts_when_every_reading_of_the_clock_is_later()
    {
        var t = await TeamAsync(TaskState.Review);
        t.H.Time.AutoAdvanceAmount = TimeSpan.FromSeconds(1);

        await t.MoveAsync("tl", "T-1", TaskState.Done);
        Assert.NotNull(Assert.Single(await ReleaseAsync(t, "T-1")).ReleasedAt);

        // A move has one time, on the task and in the history.
        await t.MoveAsync("tl", "T-1", TaskState.Todo);
        var task = await TaskAsync(t, 1);
        Assert.Equal((task.UpdatedAt, task.UpdatedAt), (task.StatusChangedAt, task.History![^1].At));
    }
}
