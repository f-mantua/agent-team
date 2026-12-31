using AgentTeam.Contracts;
using AgentTeam.Core.Domain;
using AgentTeam.TestSupport;
using static AgentTeam.TestSupport.PullRequestStates;

namespace AgentTeam.Cli.Tests;

/// <summary>`team task link|unlink`, `team pr list` and the pull requests in `team task show`.</summary>
public class PullRequestCommandTests
{
    /// <summary>Tasks T-1 to T-<paramref name="tasks"/>, all in done.</summary>
    private static async Task<(CliHarness H, string Pid)> SetupAsync(int tasks = 2)
    {
        var h = await CliHarness.StartAsync();
        var pid = await h.SetupProjectAsync();
        for (var i = 1; i <= tasks; i++)
        {
            await h.RunAsync("task", "add", "Task " + i);
            foreach (var state in new[] { "doing", "review", "done" })
            {
                await h.RunAsync("task", "move", "T-" + i, state);
            }
        }
        return (h, pid);
    }

    private static string[] Lines(string text) => text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');

    [Fact]
    public async Task Link_and_unlink_say_which_tasks_have_the_pull_request()
    {
        var (h, _) = await SetupAsync();
        await using var _ = h;

        var link = await h.RunAsync("task", "link", UrlOf(51) + "/files", "T-1", "T-2");
        var json = (await h.RunAsync("task", "link", UrlOf(51), "T-1", "--json")).Json<LinkedPullRequestDto>();
        var unlink = await h.RunAsync("task", "unlink", UrlOf(51), "T-1");
        var last = await h.RunAsync("task", "unlink", UrlOf(51), "T-2");

        Assert.Equal((0, $"{UrlOf(51)} is linked to T-1, T-2."), (link.ExitCode, link.Out.Trim()));
        Assert.Equal(["T-1", "T-2"], json.Tasks.Select(t => t.Number));
        Assert.Equal($"{UrlOf(51)} is linked to T-2.", unlink.Out.Trim());
        Assert.Equal($"{UrlOf(51)} is not linked to any task.", last.Out.Trim());
    }

    [Fact]
    public async Task Release_marks_tasks_in_done_and_says_which()
    {
        var (h, _) = await SetupAsync();
        await using var _ = h;
        await h.RunAsync("task", "add", "Task 3");

        var refused = await h.RunAsync("task", "release", "T-1", "T-3");
        var released = await h.RunAsync("task", "release", "T-1", "T-2");
        var json = (await h.RunAsync("task", "release", "T-1", "--json")).Json<List<TaskDto>>();

        Assert.Equal(5, refused.ExitCode);
        Assert.StartsWith("error[invalid_transition]: T-3 is in todo", refused.Error);
        Assert.Equal((0, "Released: T-1, T-2."), (released.ExitCode, released.Out.Trim()));
        Assert.NotNull(Assert.Single(json).ReleasedAt);
    }

    [Fact]
    public async Task Link_errors_have_their_exit_codes()
    {
        var (h, _) = await SetupAsync(1);
        await using var _ = h;

        var address = await h.RunAsync("task", "link", "http://github.com/o/r/pull/1", "T-1");
        var task = await h.RunAsync("task", "link", UrlOf(1), "T-1", "T-9");
        var noTask = await h.RunAsync("task", "link", UrlOf(1));

        Assert.Equal((2, 4), (address.ExitCode, task.ExitCode));
        Assert.StartsWith("error[validation_error]", address.Error);
        Assert.StartsWith("error[task_not_found]", task.Error);
        Assert.NotEqual(0, noTask.ExitCode);
        Assert.Equal("No pull requests.", (await h.RunAsync("pr", "list")).Out.Trim());
    }

    [Fact]
    public async Task Task_show_lists_the_pull_requests_with_their_state()
    {
        var (h, pid) = await SetupAsync();
        await using var _ = h;
        (string Url, PullRequestState State, PullRequestProblem? Problem)[] all =
        [
            (UrlOf(1), PullRequestState.Unchecked, null), (UrlOf(2), PullRequestState.Open, null), (UrlOf(3), PullRequestState.Draft, null),
            (UrlOf(4), PullRequestState.Merged, null), (UrlOf(5), PullRequestState.Closed, null), (UrlOf(6), PullRequestState.Open, PullRequestProblem.NotFound),
        ];
        for (var i = 0; i < all.Length; i++)
        {
            await h.RunAsync("task", "link", all[i].Url, "T-1");
            await h.Store.SetPullRequestAsync(pid, i + 1, all[i].State, all[i].Problem);
        }
        await h.RunAsync("task", "link", "https://git.example.org/7", "T-1");

        var show = Lines((await h.RunAsync("task", "show", "T-1")).Out);
        var other = await h.RunAsync("task", "show", "T-2");

        var start = Array.IndexOf(show, "  pull requests (needs you: a PR was closed without a merge or could not be checked):");
        Assert.Equal(
            [
                $"    not checked yet            {UrlOf(1)}",
                $"    open                       {UrlOf(2)}",
                $"    draft                      {UrlOf(3)}",
                $"    merged                     {UrlOf(4)}",
                $"    closed without a merge     {UrlOf(5)}",
                $"    could not be checked       {UrlOf(6)}",
                "    not checked automatically  https://git.example.org/7",
            ], show.Skip(start + 1).Take(7));
        Assert.DoesNotContain("pull requests", other.Out);
    }

    [Fact]
    public async Task Pr_list_starts_with_what_waits_for_a_merge_then_what_needs_the_human()
    {
        var (h, pid) = await SetupAsync(4);
        await using var _ = h;
        foreach (var (number, state, tasks) in new (int, PullRequestState, string[])[]
        {
            (1, PullRequestState.Draft, ["T-1"]), (2, PullRequestState.Merged, ["T-2"]), (3, PullRequestState.Open, ["T-3", "T-4"]),
        })
        {
            await h.RunAsync(["task", "link", UrlOf(number), .. tasks]);
            await h.Store.SetPullRequestAsync(pid, number, state);
        }

        var lines = Lines((await h.RunAsync("pr", "list")).Out);

        Assert.Equal(
            [
                "Waiting for a merge:",
                $"  open    {UrlOf(3)}",
                "    T-3    done     Task 3",
                "    T-4    done     Task 4",
                "Needs you:",
                $"  merged  {UrlOf(2)}",
                "    T-2    done     Task 2  (PR merged, task not released)",
                "Others:",
                $"  draft   {UrlOf(1)}",
                "    T-1    done     Task 1",
                "Never checked: these states may not be up to date.",
            ], lines);
        Assert.Equal(["o/r", "o/r", "o/r"], (await h.RunAsync("pr", "list", "--json")).Json<PullRequestListDto>().PullRequests.Select(p => p.Repository));
    }

    [Fact]
    public async Task Pr_list_says_when_the_states_were_checked()
    {
        var (h, pid) = await SetupAsync(1);
        await using var _ = h;
        await h.RunAsync("task", "link", UrlOf(1), "T-1");
        var now = DateTimeOffset.UtcNow;
        var recent = new PullRequestCheckStatus(pid) { LastSuccessAt = now };
        var old = new PullRequestCheckStatus(pid) { LastSuccessAt = now.AddHours(-1) };

        await h.Store.SetCheckAsync(recent);
        Assert.Equal($"Checked {recent.LastSuccessAt.Value.ToLocalTime():yyyy-MM-dd HH:mm}.", Lines((await h.RunAsync("pr", "list")).Out)[^1]);

        await h.Store.SetCheckAsync(old);
        Assert.Equal($"Checked {old.LastSuccessAt.Value.ToLocalTime():yyyy-MM-dd HH:mm}: these states may not be up to date.",
            Lines((await h.RunAsync("pr", "list")).Out)[^1]);
    }
}
