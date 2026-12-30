using System.Net.Http.Json;
using AgentTeam.Contracts;

namespace AgentTeam.E2E.Tests;

/// <summary>Pull requests on tasks with a real server and database (specs/011-task-pull-requests/quickstart.md).</summary>
public class PullRequestScenarioTests
{
    private const string Url = "https://github.com/o/r/pull/51";

    [Fact]
    public async Task One_pull_request_on_a_task_in_done_and_one_in_review_survives_a_restart()
    {
        await using var h = await E2EHarness.StartAsync();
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
}
