using AgentTeam.Contracts;
using AgentTeam.FakeCli;
using static AgentTeam.TestSupport.PullRequestStates;

namespace AgentTeam.Cli.Tests.PullRequests;

/// <summary>`team pr check` with a fake `gh` (specs/011-task-pull-requests FR-013 to FR-017, FR-022).</summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class PullRequestCheckCommandTests : IDisposable
{
    private readonly FakeGh gh;

    public PullRequestCheckCommandTests()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "sh script");
        gh = new FakeGh();
    }

    public void Dispose() => gh?.Dispose();

    /// <summary>T-1, T-2, … in review, each linked to the pull request with its number.</summary>
    private async Task<CliHarness> SetupAsync(int tasks = 1)
    {
        var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        h.Variables["PATH"] = gh.Directory + Path.PathSeparator + "/usr/bin" + Path.PathSeparator + "/bin";
        for (var i = 1; i <= tasks; i++)
        {
            await h.RunAsync("task", "add", "Task " + i);
            await h.RunAsync("task", "move", "T-" + i, "doing");
            await h.RunAsync("task", "move", "T-" + i, "review");
            await h.RunAsync("task", "link", UrlOf(i), "T-" + i);
        }
        return h;
    }

    private static string[] Lines(CliResult result) => result.Out.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');

    [Fact]
    public async Task Check_says_what_changed_and_the_next_one_reads_only_what_is_not_merged()
    {
        await using var h = await SetupAsync(4);
        gh.Answer(1, GhAnswers.PullRequest("closed", merged: true));
        gh.Answer(2, GhAnswers.PullRequest("open"));
        gh.Answer(3, GhAnswers.PullRequest("closed"));
        gh.Answer(4, GhAnswers.Response("404 Not Found", "{}"), "gh: Not Found (HTTP 404)", 1);

        var first = await h.RunAsync("pr", "check");
        var second = await h.RunAsync("pr", "check");

        Assert.Equal((0, ""), (first.ExitCode, first.Error));
        Assert.Equal(
            [
                "Checked 4 pull requests.",
                $"  merged                  {UrlOf(1)}",
                $"  open                    {UrlOf(2)}",
                $"  closed without a merge  {UrlOf(3)}",
                $"  could not be checked    {UrlOf(4)}",
                "Released: T-1.",
            ], Lines(first));
        Assert.Equal((0, "Checked 3 pull requests: nothing changed."), (second.ExitCode, second.Out.Trim()));
        Assert.Contains("status: done, released", (await h.RunAsync("task", "show", "T-1")).Out);
        Assert.Equal(7, gh.Calls.Count);
        Assert.All(gh.Calls, c => Assert.Matches(@"^api -i --hostname github\.com repos/o/r/pulls/\d prompt=1 color=1 debug=$", c));
    }

    [Fact]
    public async Task Without_a_pull_request_to_read_github_is_not_contacted()
    {
        await using var h = await SetupAsync(1);
        await h.RunAsync("task", "unlink", UrlOf(1), "T-1");
        await h.RunAsync("task", "link", "https://git.example.org/7", "T-1");

        var check = await h.RunAsync("pr", "check");

        Assert.Equal((0, "No pull request to check."), (check.ExitCode, check.Out.Trim()));
        Assert.Empty(gh.Calls);
    }

    [Theory]
    [InlineData("", "error connecting to api.github.com token gho_do_not_show", "GitHub could not be reached.")]
    [InlineData("", "please run: gh auth login gho_do_not_show", "Nobody is signed in to GitHub on this PC: run `gh auth login`.")]
    [InlineData("gho_do_not_show", "gho_do_not_show", "GitHub gave an unexpected answer.")]
    public async Task A_check_that_stops_says_why_in_our_words_and_changes_no_task(string output, string error, string expected)
    {
        await using var h = await SetupAsync(2);
        h.Variables["GH_DEBUG"] = "api";
        gh.Answer(1, GhAnswers.PullRequest("closed", merged: true));
        gh.Answer(2, output, error, 1);

        var check = await h.RunAsync("pr", "check");
        var list = await h.RunAsync("pr", "list");

        Assert.Equal((1, $"error[github_check_failed]: {expected} No task was changed."), (check.ExitCode, check.Error.Trim()));
        Assert.DoesNotContain("gho_", check.Out + check.Error + list.Out);
        Assert.Contains("review", (await h.RunAsync("task", "show", "T-1")).Out);
        Assert.Equal($"The last check failed: {expected}", Lines(list)[^1]);
        Assert.All(gh.Calls, c => Assert.EndsWith("debug=", c));
    }

    [Fact]
    public async Task Without_gh_it_says_what_to_install()
    {
        await using var h = await SetupAsync(1);
        h.Variables["PATH"] = h.Dirs.Root;

        var check = await h.RunAsync("pr", "check");

        Assert.Equal((1, "error[github_check_failed]: The program `gh` (GitHub CLI) was not found on PATH: install it and run `gh auth login`. No task was changed."),
            (check.ExitCode, check.Error.Trim()));
    }

    [Fact]
    public async Task Json_gives_what_the_server_answered()
    {
        await using var h = await SetupAsync(1);
        gh.Answer(1, GhAnswers.PullRequest("closed", merged: true));

        var changed = (await h.RunAsync("pr", "check", "--json")).Json<PullRequestReportDto>();

        Assert.Equal((PullRequestState.Merged, GhAnswers.Commit), (Assert.Single(changed.PullRequests).State, changed.PullRequests[0].MergeCommit));
        Assert.Equal("T-1", Assert.Single(changed.Released).Number);
    }
}
