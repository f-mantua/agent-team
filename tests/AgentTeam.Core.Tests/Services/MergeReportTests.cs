using AgentTeam.Contracts;
using AgentTeam.Core.Domain;
using AgentTeam.TestSupport;
using static AgentTeam.Core.Tests.Services.PullRequestTeam;

namespace AgentTeam.Core.Tests.Services;

/// <summary>Recording what a check read: the rule that releases tasks (specs/011-task-pull-requests FR-018 to FR-023).</summary>
public class MergeReportTests
{
    private const string Commit = "51fc89d0c0ffee51fc89d0c0ffee51fc89d0c0ff";
    private static readonly DateTimeOffset MergedAt = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

    private static PullRequestResultDto Result(string id, PullRequestReading state) =>
        state == PullRequestReading.Merged ? new() { Id = id, State = state, MergeCommit = Commit, MergedAt = MergedAt } : new() { Id = id, State = state };

    /// <summary>Reports the same state for the pull requests with these numbers, as dev-1.</summary>
    private static async Task<PullRequestReportDto> ReportAsync(Team1 t, PullRequestReading state, params int[] numbers)
    {
        var known = (await t.Core.PullRequests.ListAsync(t["dev-1"])).PullRequests;
        return await SendAsync(t, new() { Results = [.. numbers.Select(n => Result(known.Single(p => p.Number == n).Id, state))] });
    }

    private static Task<PullRequestReportDto> SendAsync(Team1 t, PullRequestReportRequest report) =>
        t.Core.MergeReports.RecordAsync(t["dev-1"], report);

    private static Task<TaskDto> TaskAsync(Team1 t, string task = "T-1") => t.Core.Tasks.GetAsync(t["dev-1"], task);

    private static async Task<PullRequestListDto> ListAsync(Team1 t) => await t.Core.PullRequests.ListAsync(t["dev-1"]);

    [Theory]
    [InlineData(TaskState.Done)]
    [InlineData(TaskState.Review)]
    public async Task A_merge_releases_a_finished_task(TaskState from)
    {
        var t = await TeamAsync(from, PullRequestState.Open);
        t.H.Time.Advance(TimeSpan.FromMinutes(1));
        var at = t.H.Time.GetUtcNow();
        var events = await t.EventKindsAsync();

        var changed = await ReportAsync(t, PullRequestReading.Merged, 1);

        var task = await TaskAsync(t);
        Assert.Equal((TaskState.Done, at), (task.Status, task.ReleasedAt));
        var last = task.History![^1];
        Assert.Equal((at, "dev-1", from, TaskState.Done, "released: o/r#1 merged as 51fc89d"),
            (last.At, last.Actor, last.FromStatus, last.ToStatus, last.Reason));
        var pullRequest = Assert.Single(changed.PullRequests);
        Assert.Equal((PullRequestState.Merged, Commit, MergedAt, at),
            (pullRequest.State, pullRequest.MergeCommit, pullRequest.MergedAt, pullRequest.CheckedAt));
        Assert.Equal(pullRequest, Assert.Single(task.PullRequests!));
        var released = Assert.Single(changed.Released);
        Assert.Equal(("T-1", TaskState.Done, at, null), (released.Number, released.Status, released.ReleasedAt, released.MergeStatus));
        // Nobody gets a message.
        Assert.Equal([EventKinds.PullRequestUpdated, EventKinds.TaskUpdated], (await t.EventKindsAsync()).Skip(events.Count));
    }

    [Theory]
    [InlineData(TaskState.Done)]
    [InlineData(TaskState.Review)]
    public async Task The_move_and_the_mark_have_the_same_time(TaskState from)
    {
        var t = await TeamAsync(from, PullRequestState.Open);
        t.H.Time.AutoAdvanceAmount = TimeSpan.FromSeconds(1);

        await ReportAsync(t, PullRequestReading.Merged, 1);

        var task = await TaskAsync(t);
        Assert.Equal((task.History![^1].At, task.History[^1].At), (task.ReleasedAt, task.UpdatedAt));
    }

    [Theory]
    [InlineData(TaskState.Todo)]
    [InlineData(TaskState.Doing)]
    [InlineData(TaskState.Blocked)]
    public async Task A_merge_leaves_an_unfinished_task_to_the_human(TaskState state)
    {
        var t = await TeamAsync(state, PullRequestState.Open);
        var before = await TaskAsync(t);

        Assert.Empty((await ReportAsync(t, PullRequestReading.Merged, 1)).Released);

        var after = await TaskAsync(t);
        Assert.Equal((state, before.Version, before.History!.Count), (after.Status, after.Version, after.History!.Count));
        Assert.Equal(MergeStatus.MergedNotReleased, after.MergeStatus);
    }

    [Fact]
    public async Task A_task_with_two_pull_requests_waits_for_both()
    {
        var t = await TeamAsync(TaskState.Review, PullRequestState.Open, PullRequestState.Open);

        Assert.Empty((await ReportAsync(t, PullRequestReading.Merged, 1)).Released);
        Assert.Equal(TaskState.Review, (await TaskAsync(t)).Status);

        Assert.Single((await ReportAsync(t, PullRequestReading.Merged, 2)).Released);
        // Each pull request is in the history; the first entry is the move.
        Assert.Equal([(TaskState.Review, "released: o/r#1 merged as 51fc89d"), (TaskState.Done, "released: o/r#2 merged as 51fc89d")],
            (await TaskAsync(t)).History!.TakeLast(2).Select(h => (h.FromStatus!.Value, h.Reason)));
    }

    [Fact]
    public async Task One_pull_request_releases_all_its_finished_tasks()
    {
        var t = await TeamAsync(TaskState.Done, PullRequestState.Open);
        await t.AddTaskAsync("dev-1", TaskState.Review);
        await t.AddTaskAsync("dev-1", TaskState.Doing);
        await t.LinkAsync(1, "T-2", "T-3");

        var changed = await ReportAsync(t, PullRequestReading.Merged, 1);

        Assert.Equal(["T-1", "T-2"], changed.Released.Select(r => r.Number));
        Assert.Equal(TaskState.Doing, (await TaskAsync(t, "T-3")).Status);
    }

    [Fact]
    public async Task Repeating_a_check_leaves_no_trace_but_its_time()
    {
        var t = await TeamAsync(TaskState.Done, PullRequestState.Open, PullRequestState.Open);
        await ReportAsync(t, PullRequestReading.Merged, 1, 2);
        var before = await TaskAsync(t);
        var events = await t.EventKindsAsync();

        for (var i = 0; i < 10; i++)
        {
            t.H.Time.Advance(TimeSpan.FromMinutes(5));
            var again = await ReportAsync(t, PullRequestReading.Merged, 1, 2);
            Assert.Empty(again.PullRequests);
            Assert.Empty(again.Released);
        }

        var after = await TaskAsync(t);
        Assert.Equal((before.Version, before.ReleasedAt, before.History!.Count), (after.Version, after.ReleasedAt, after.History!.Count));
        Assert.Equal(events, await t.EventKindsAsync());
        Assert.Equal(t.H.Time.GetUtcNow(), (await ListAsync(t)).Check.LastSuccessAt);
    }

    [Fact]
    public async Task Two_checks_at_once_record_a_merge_once()
    {
        var t = await TeamAsync(TaskState.Review, PullRequestState.Open);

        var both = await Task.WhenAll(ReportAsync(t, PullRequestReading.Merged, 1), ReportAsync(t, PullRequestReading.Merged, 1));

        Assert.Single(both.SelectMany(r => r.Released));
        Assert.Single((await TaskAsync(t)).History!, h => h.Reason?.StartsWith("released", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task An_old_merge_does_not_release_a_reopened_task_again()
    {
        var t = await TeamAsync(TaskState.Done, PullRequestState.Open);
        await ReportAsync(t, PullRequestReading.Merged, 1);
        await t.MoveAsync("dev-1", "T-1", TaskState.Todo, TaskState.Doing, TaskState.Review, TaskState.Done);

        Assert.Empty((await ReportAsync(t, PullRequestReading.Merged, 1)).Released);

        var task = await TaskAsync(t);
        Assert.Equal((null, MergeStatus.MergedNotReleased), (task.ReleasedAt, task.MergeStatus));
    }

    [Fact]
    public async Task A_task_released_by_hand_keeps_its_mark()
    {
        var t = await TeamAsync(TaskState.Done, PullRequestState.Open);
        await t.Core.Releases.ReleaseAsync(t["dev-1"], new ReleaseTasksRequest { Tasks = ["T-1"] });
        var before = await TaskAsync(t);
        t.H.Time.Advance(TimeSpan.FromMinutes(1));

        Assert.Empty((await ReportAsync(t, PullRequestReading.Merged, 1)).Released);

        var after = await TaskAsync(t);
        Assert.Equal((before.ReleasedAt, before.Version), (after.ReleasedAt, after.Version));
    }

    [Theory]
    [InlineData(PullRequestReading.Open, PullRequestState.Open, null, MergeStatus.WaitingForMerge)]
    [InlineData(PullRequestReading.Draft, PullRequestState.Draft, null, null)]
    [InlineData(PullRequestReading.Closed, PullRequestState.Closed, null, MergeStatus.NeedsHuman)]
    [InlineData(PullRequestReading.NotFound, PullRequestState.Unchecked, PullRequestProblem.NotFound, MergeStatus.NeedsHuman)]
    public async Task Without_a_merge_only_the_pull_request_changes(PullRequestReading read, PullRequestState state,
        PullRequestProblem? problem, MergeStatus? expected)
    {
        var t = await TeamAsync(TaskState.Done, PullRequestState.Unchecked);
        var before = await TaskAsync(t);

        var changed = await ReportAsync(t, read, 1);

        Assert.Empty(changed.Released);
        var pullRequest = Assert.Single(changed.PullRequests);
        Assert.Equal((state, problem, null), (pullRequest.State, pullRequest.Problem, pullRequest.MergeCommit));
        // Only a reading that found the pull request counts as one.
        Assert.Equal(problem is null, pullRequest.CheckedAt is not null);
        var after = await TaskAsync(t);
        Assert.Equal((before.Version, null, expected), (after.Version, after.ReleasedAt, after.MergeStatus));
    }

    [Theory]
    [InlineData(PullRequestReading.Closed)]
    [InlineData(PullRequestReading.NotFound)]
    public async Task A_pull_request_that_comes_back_can_still_be_merged(PullRequestReading before)
    {
        var t = await TeamAsync(TaskState.Done, PullRequestState.Open);
        await ReportAsync(t, before, 1);

        Assert.Single((await ReportAsync(t, PullRequestReading.Merged, 1)).Released);

        Assert.Null(Assert.Single((await TaskAsync(t)).PullRequests!).Problem);
    }

    [Theory]
    [InlineData(PullRequestReading.Open)]
    [InlineData(PullRequestReading.Closed)]
    [InlineData(PullRequestReading.NotFound)]
    public async Task Merged_is_final(PullRequestReading later)
    {
        var t = await TeamAsync(TaskState.Done, PullRequestState.Open);
        await ReportAsync(t, PullRequestReading.Merged, 1);
        var before = Assert.Single((await TaskAsync(t)).PullRequests!);

        Assert.Empty((await ReportAsync(t, later, 1)).PullRequests);

        Assert.Equal(before, Assert.Single((await TaskAsync(t)).PullRequests!));
    }

    [Fact]
    public async Task What_the_project_does_not_check_is_ignored()
    {
        var t = await TeamAsync(TaskState.Done, PullRequestState.Open);
        await t.Core.PullRequests.LinkAsync(t["dev-1"], new PullRequestLinkRequest { Url = "https://git.example.org/7", Tasks = ["T-1"] });
        var known = (await ListAsync(t)).PullRequests;
        await t.Core.PullRequests.UnlinkAsync(t["dev-1"], new PullRequestLinkRequest { Url = PullRequestStates.UrlOf(1), Tasks = ["T-1"] });

        // No longer linked, on another host, and unknown.
        var changed = await SendAsync(t, new() { Results = [.. known.Select(p => p.Id).Append("x").Select(id => Result(id, PullRequestReading.Merged))] });

        Assert.Empty(changed.PullRequests);
        Assert.Null((await TaskAsync(t)).ReleasedAt);
    }

    [Fact]
    public async Task A_check_that_stopped_is_shown_until_the_next_good_one()
    {
        var t = await TeamAsync(TaskState.Done, PullRequestState.Open);
        await ReportAsync(t, PullRequestReading.Open, 1);
        var success = t.H.Time.GetUtcNow();
        var before = (await ListAsync(t)).PullRequests[0] with { Tasks = [] };
        var events = await t.EventKindsAsync();
        t.H.Time.Advance(TimeSpan.FromMinutes(16));

        await SendAsync(t, new() { Problem = PullRequestCheckProblem.SignedOut });
        await SendAsync(t, new() { Problem = PullRequestCheckProblem.SignedOut });

        var list = await ListAsync(t);
        Assert.Equal((success, PullRequestCheckProblem.SignedOut, false), (list.Check.LastSuccessAt, list.Check.LastProblem, list.Check.UpToDate));
        Assert.Equal(before.ToString(), (list.PullRequests[0] with { Tasks = before.Tasks }).ToString());

        await ReportAsync(t, PullRequestReading.Open, 1);

        Assert.Equal((null, true), ((await ListAsync(t)).Check.LastProblem, (await ListAsync(t)).Check.UpToDate));
        // The problem appeared once and ended once.
        Assert.Equal([EventKinds.PullRequestCheck, EventKinds.PullRequestCheck], (await t.EventKindsAsync()).Skip(events.Count));
    }

    public static TheoryData<string, PullRequestReportRequest> Wrong => new()
    {
        { "results", new() },
        { "results", new() { Results = [] } },
        { "results", new() { Results = [Result("a", PullRequestReading.Open)], Problem = PullRequestCheckProblem.Unexpected } },
        { "results", new() { Results = [null!] } },
        { "results", new() { Results = [.. Enumerable.Range(0, 1001).Select(i => Result("p" + i, PullRequestReading.Open))] } },
        { "mergeCommit", new() { Results = [Result("a", PullRequestReading.Merged) with { MergeCommit = null }] } },
        { "mergeCommit", new() { Results = [Result("a", PullRequestReading.Merged) with { MergeCommit = Commit[1..] }] } },
        { "mergeCommit", new() { Results = [Result("a", PullRequestReading.Merged) with { MergeCommit = "g" + Commit[1..] }] } },
        { "mergedAt", new() { Results = [Result("a", PullRequestReading.Merged) with { MergedAt = null }] } },
        { "state", new() { Results = [Result("a", (PullRequestReading)99)] } },
        { "problem", new() { Problem = (PullRequestCheckProblem)99 } },
    };

    [Theory]
    [MemberData(nameof(Wrong), DisableDiscoveryEnumeration = true)]
    public async Task A_wrong_report_is_refused_whole(string field, PullRequestReportRequest report)
    {
        var t = await TeamAsync(TaskState.Done, PullRequestState.Open);
        var id = Assert.Single((await ListAsync(t)).PullRequests).Id;
        var withGoodOne = report.Results is { Count: 1 } && report.Problem is null
            ? report with { Results = [Result(id, PullRequestReading.Merged), .. report.Results] } : report;

        var error = await Assert.ThrowsAsync<TeamException>(() => SendAsync(t, withGoodOne));

        Assert.Equal((ErrorCodes.ValidationError, field), (error.Code, error.Details!["field"]!.ToString()));
        Assert.Null((await TaskAsync(t)).ReleasedAt);
        var check = (await ListAsync(t)).Check;
        Assert.Equal((null, null), (check.LastSuccessAt, check.LastProblem));
    }
}
