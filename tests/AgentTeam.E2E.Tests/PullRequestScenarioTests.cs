using System.Net.Http.Json;
using System.Text;
using AgentTeam.Contracts;
using AgentTeam.FakeCli;

namespace AgentTeam.E2E.Tests;

/// <summary>Pull requests on tasks with a real server and database (specs/011-task-pull-requests/quickstart.md).</summary>
public class PullRequestScenarioTests
{
    private const string Url = "https://github.com/o/r/pull/51";

    /// <summary>T-1 in done and T-2 in review, and the member dev-1.</summary>
    private static async Task<(string Dir, string Pid)> SetupAsync(E2EHarness h)
    {
        var dir = h.NewProjectDir("shop");
        var pid = await h.InitProjectAsync(dir, "shop", ("dev-1", "dev"));
        foreach (var (number, states) in new (string, string[])[] { ("T-1", ["doing", "review", "done"]), ("T-2", ["doing", "review"]) })
        {
            await h.TeamAsync(dir, "--as", "human", "task", "add", "Task " + number);
            foreach (var state in states)
            {
                await h.TeamAsync(dir, "--as", "human", "task", "move", number, state);
            }
        }
        return (dir, pid);
    }

    [Fact]
    public async Task One_pull_request_on_a_task_in_done_and_one_in_review_survives_a_restart()
    {
        await using var h = await E2EHarness.StartAsync();
        var (dir, pid) = await SetupAsync(h);

        var link = await h.TeamAsync(dir, "--as", "dev-1", "task", "link", Url + "/files", "T-1", "T-2");
        Assert.Equal((0, $"{Url} is linked to T-1, T-2."), (link.ExitCode, link.Out.Trim()));
        await h.StopServerAsync();
        await h.StartServerAsync();

        var list = (await h.TeamAsync(dir, "--as", "human", "--json", "pr", "list")).Json<PullRequestListDto>();
        Assert.Equal([("T-1", MergeStatus.WaitingForMerge), ("T-2", (MergeStatus?)null)],
            Assert.Single(list.PullRequests).Tasks.Select(t => (t.Number, t.MergeStatus)));
        var show = await h.TeamAsync(dir, "--as", "dev-1", "task", "show", "T-1");
        Assert.Contains("pull requests (waiting for a merge):", show.Out);
        Assert.Contains("reason: linked PR " + Url, show.Out);

        using var human = h.Http(h.Token(pid, "human"));
        var view = await human.GetFromJsonAsync<BoardViewDto>(Routes.Fill(Routes.BoardView, ("projectId", pid)), TeamJson.Options,
            TestContext.Current.CancellationToken);
        Assert.All(view!.Tasks, t => Assert.Equal(Url, Assert.Single(t.PullRequests!).Url));
    }

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task A_check_releases_merged_work_once_and_wakes_nobody()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sh script");
        const string token = "gho_do_not_store";
        await using var h = await E2EHarness.StartAsync();
        using var gh = new FakeGh();
        h.PathVariable = gh.Directory + ":/usr/bin:/bin";
        var (dir, pid) = await SetupAsync(h);
        await h.TeamAsync(dir, "--as", "dev-1", "task", "link", Url, "T-1", "T-2");
        using var human = h.Http(h.Token(pid, "human"));
        async Task<(string Events, string Inbox)> TraceAsync() =>
            (await human.GetStringAsync(Routes.Fill(Routes.Events, ("projectId", pid)), TestContext.Current.CancellationToken),
                (await h.TeamAsync(dir, "--as", "dev-1", "inbox")).Out);
        async Task<TaskDto> TaskAsync(string number) => (await h.TeamAsync(dir, "--as", "human", "--json", "task", "show", number)).Json<TaskDto>();
        var inbox = (await TraceAsync()).Inbox;

        gh.Answer(51, GhAnswers.PullRequest("closed"));
        await h.TeamAsync(dir, "--as", "human", "pr", "check");
        Assert.Equal((TaskState.Review, MergeStatus.NeedsHuman), ((await TaskAsync("T-2")).Status, (await TaskAsync("T-2")).MergeStatus));

        gh.Answer(51, "", "no connection " + token, 1);
        var failed = await h.TeamAsync(dir, "--as", "human", "pr", "check");
        Assert.Equal(1, failed.ExitCode);

        gh.Answer(51, GhAnswers.PullRequest("closed", merged: true), token);
        var first = await h.TeamAsync(dir, "--as", "human", "pr", "check");
        Assert.EndsWith("Released: T-1, T-2.", first.Out.Trim());
        var after = await TraceAsync();
        await h.StopServerAsync();
        await h.StartServerAsync();
        var second = await h.TeamAsync(dir, "--as", "human", "pr", "check");

        Assert.Equal("No pull request to check.", second.Out.Trim());
        Assert.Equal(after, await TraceAsync());
        Assert.Equal(inbox, after.Inbox);
        foreach (var number in new[] { "T-1", "T-2" })
        {
            var task = await TaskAsync(number);
            Assert.Equal((TaskState.Done, true), (task.Status, task.ReleasedAt is not null));
            Assert.Equal("released: o/r#51 merged as 51fc89d", task.History![^1].Reason);
        }
        Assert.DoesNotContain(token, failed.Out + failed.Error + first.Out + first.Error + after.Events);
        await h.StopServerAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Assert.All(Directory.EnumerateFiles(h.Root, "*", SearchOption.AllDirectories),
            file => Assert.False(File.ReadAllBytes(file).AsSpan().IndexOf(Encoding.UTF8.GetBytes(token)) >= 0, file));
    }
}
