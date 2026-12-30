using AgentTeam.Contracts;
using AgentTeam.Core.Domain;
using AgentTeam.TestSupport;
using static AgentTeam.Contracts.PullRequestState;
using static AgentTeam.TestSupport.PullRequestStates;

namespace AgentTeam.Core.Tests.Services;

/// <summary>What a task with pull requests waits for, and whether the states are recent (data-model.md Task.mergeStatus).</summary>
public class MergeStatusTests
{
    /// <summary>T-1 moved to <paramref name="state"/>, linked to one pull request for each state given.</summary>
    private static async Task<Team1> TeamAsync(TaskState state, params PullRequestState[] pullRequests)
    {
        var t = await Team1.CreateAsync(("dev-1", "dev", "default"));
        await t.Core.Tasks.CreateAsync(t["dev-1"], new CreateTaskRequest { Title = "Login" });
        TaskState[] path = state switch
        {
            TaskState.Todo => [],
            TaskState.Blocked => [TaskState.Blocked],
            _ => [.. new[] { TaskState.Doing, TaskState.Review, TaskState.Done }.TakeWhile(s => s <= state)],
        };
        foreach (var to in path)
        {
            await t.Core.Tasks.UpdateStatusAsync(t["dev-1"], "T-1", new UpdateTaskStatusRequest { Status = to, Reason = "because" });
        }
        for (var i = 0; i < pullRequests.Length; i++)
        {
            await t.Core.PullRequests.LinkAsync(t["dev-1"], new PullRequestLinkRequest { Url = UrlOf(i + 1), Tasks = ["T-1"] });
            await t.H.Store.SetPullRequestAsync(t.ProjectId, i + 1, pullRequests[i]);
        }
        return t;
    }

    private static async Task<MergeStatus?> StatusAsync(Team1 t)
    {
        var task = await t.Core.Tasks.GetAsync(t["dev-1"], "T-1");
        // The list of pull requests says the same.
        Assert.All((await t.Core.PullRequests.ListAsync(t["dev-1"])).PullRequests,
            p => Assert.Equal(task.MergeStatus, Assert.Single(p.Tasks).MergeStatus));
        return task.MergeStatus;
    }

    public static TheoryData<TaskState, PullRequestState[], MergeStatus?> Table => new()
    {
        { TaskState.Done, [Open], MergeStatus.WaitingForMerge },
        { TaskState.Done, [Unchecked], MergeStatus.WaitingForMerge },
        { TaskState.Done, [Open, Merged], MergeStatus.WaitingForMerge },
        { TaskState.Done, [Draft], null },
        { TaskState.Done, [Open, Draft], null },
        { TaskState.Done, [Draft, Merged], null },
        { TaskState.Done, [Merged], MergeStatus.MergedNotReleased },
        { TaskState.Done, [Merged, Merged], MergeStatus.MergedNotReleased },
        { TaskState.Done, [Closed], MergeStatus.NeedsHuman },
        { TaskState.Done, [Closed, Open, Merged], MergeStatus.NeedsHuman },
        { TaskState.Review, [Open], null },
        { TaskState.Todo, [Open], null },
        { TaskState.Todo, [Merged], MergeStatus.MergedNotReleased },
        { TaskState.Doing, [Merged], MergeStatus.MergedNotReleased },
        { TaskState.Doing, [Merged, Open], null },
        { TaskState.Blocked, [Merged], MergeStatus.MergedNotReleased },
        { TaskState.Doing, [Closed], MergeStatus.NeedsHuman },
    };

    [Theory]
    [MemberData(nameof(Table))]
    public async Task The_status_follows_the_task_and_its_pull_requests(TaskState state, PullRequestState[] pullRequests, MergeStatus? expected)
    {
        Assert.Equal(expected, await StatusAsync(await TeamAsync(state, pullRequests)));
    }

    [Fact]
    public async Task A_pull_request_that_cannot_be_read_needs_the_human()
    {
        var t = await TeamAsync(TaskState.Done, Open, Open);

        await t.H.Store.SetPullRequestAsync(t.ProjectId, 2, Open, PullRequestProblem.NotFound);

        Assert.Equal(MergeStatus.NeedsHuman, await StatusAsync(t));
    }

    [Theory]
    [InlineData(Merged)]
    [InlineData(Closed)]
    [InlineData(Open)]
    public async Task A_released_task_waits_for_nothing(PullRequestState state)
    {
        var t = await TeamAsync(TaskState.Done, state);

        await t.H.Store.MarkReleasedAsync(t.ProjectId, 1, t.H.Time.GetUtcNow());

        Assert.Null(await StatusAsync(t));
    }

    [Theory]
    [InlineData(Open, null, false)]
    [InlineData(Unchecked, null, false)]
    [InlineData(Draft, 16, false)]
    [InlineData(Open, 15, true)]
    [InlineData(Merged, null, true)]
    [InlineData(Closed, 60, true)]
    public async Task The_states_are_recent_for_15_minutes_after_a_successful_check(PullRequestState state, int? minutesAgo, bool upToDate)
    {
        var t = await TeamAsync(TaskState.Done, Merged, state);
        var now = t.H.Time.GetUtcNow();
        var check = new PullRequestCheckStatus(t.ProjectId)
        {
            Periodic = true,
            LastSuccessAt = now.AddMinutes(-minutesAgo ?? 0),
            LastProblem = PullRequestCheckProblem.Unreachable,
        };
        await t.H.Store.SetCheckAsync(minutesAgo is null ? check with { LastSuccessAt = null } : check);

        var shown = (await t.Core.PullRequests.ListAsync(t["dev-1"])).Check;

        Assert.Equal((true, upToDate, PullRequestCheckProblem.Unreachable), (shown.Periodic, shown.UpToDate, shown.LastProblem));
        Assert.Equal(minutesAgo is null ? null : now.AddMinutes(-minutesAgo.Value), shown.LastSuccessAt);
    }

    [Fact]
    public async Task A_pull_request_on_another_host_is_never_out_of_date()
    {
        var t = await TeamAsync(TaskState.Done);
        await t.Core.PullRequests.LinkAsync(t["dev-1"], new PullRequestLinkRequest { Url = "https://git.example.org/7", Tasks = ["T-1"] });

        Assert.True((await t.Core.PullRequests.ListAsync(t["dev-1"])).Check.UpToDate);
        Assert.Equal(MergeStatus.WaitingForMerge, await StatusAsync(t));
    }
}
