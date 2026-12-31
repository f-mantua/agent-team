using AgentTeam.Cli.PullRequests;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;
using AgentTeam.FakeCli;
using static AgentTeam.FakeCli.GhAnswers;

namespace AgentTeam.Cli.Tests.PullRequests;

/// <summary>What the answers of `gh` mean (specs/011-task-pull-requests/contracts/pull-requests.md "Reading GitHub").</summary>
public class GitHubReaderTests
{
    private const string NotFoundBody = """{"message":"Not Found","status":"404"}""";

    private static PullRequestDto Linked(int number, string url = "https://github.com/o/r/pull/") =>
        new() { Id = "id" + number, Url = url + number, Repository = "o/r", Number = number, State = PullRequestState.Unchecked };

    private static Task<PullRequestReportRequest> ReadAsync(ProgramResult? answer) =>
        new GitHubReader((_, _) => Task.FromResult(answer)).ReadAsync([Linked(1)], TestContext.Current.CancellationToken);

    public static TheoryData<string, int, PullRequestReading> Readings => new()
    {
        { PullRequest("open"), 0, PullRequestReading.Open },
        { PullRequest("open", draft: true), 0, PullRequestReading.Draft },
        { PullRequest("closed"), 0, PullRequestReading.Closed },
        { PullRequest("closed", draft: true), 0, PullRequestReading.Closed },
        { PullRequest("closed", merged: true), 0, PullRequestReading.Merged },
        { PullRequest("closed", merged: true).Replace("\r\n", "\n", StringComparison.Ordinal), 0, PullRequestReading.Merged },
        { Response("404 Not Found", NotFoundBody), 1, PullRequestReading.NotFound },
    };

    [Theory]
    [MemberData(nameof(Readings))]
    public async Task An_answer_gives_the_state(string output, int exitCode, PullRequestReading expected)
    {
        var report = await ReadAsync(new ProgramResult(exitCode, output, "gh: something"));

        Assert.Null(report.Problem);
        // An open or closed pull request has a commit too: it must not get out.
        var merged = expected == PullRequestReading.Merged;
        Assert.Equal(new PullRequestResultDto
        {
            Id = "id1",
            State = expected,
            MergeCommit = merged ? Commit : null,
            MergedAt = merged ? new DateTimeOffset(2026, 12, 30, 13, 39, 17, TimeSpan.Zero) : null,
        }, Assert.Single(report.Results!));
    }

    [Theory]
    [InlineData(0x0085)]
    [InlineData(0x2028)]
    [InlineData(0x2029)]
    public async Task A_line_separator_in_the_description_does_not_stop_the_check(int character)
    {
        var body = PullRequest("open").Replace("{\"number\"", $"{{\"body\":\"a{(char)character}b\",\"number\"", StringComparison.Ordinal);
        Assert.Contains((char)character, body);

        var report = await ReadAsync(new ProgramResult(0, body, ""));

        Assert.Equal(PullRequestReading.Open, Assert.Single(report.Results!).State);
    }

    public static TheoryData<string, string, int, PullRequestCheckProblem> Problems => new()
    {
        { Response("401 Unauthorized", """{"message":"Bad credentials"}"""), "gh: Bad credentials (HTTP 401)", 1, PullRequestCheckProblem.SignedOut },
        { "", "To get started with GitHub CLI, please run:  gh auth login", 4, PullRequestCheckProblem.SignedOut },
        { "", "To get started with GitHub CLI, please run:  gh auth login", 1, PullRequestCheckProblem.SignedOut },
        { "", "error connecting to api.github.com", 1, PullRequestCheckProblem.Unreachable },
        { Response("403 Forbidden", "{}"), "", 1, PullRequestCheckProblem.Unexpected },
        { Response("429 Too Many Requests", "{}"), "", 1, PullRequestCheckProblem.Unexpected },
        { Response("502 Bad Gateway", "<html>"), "", 1, PullRequestCheckProblem.Unexpected },
        { "", "", 0, PullRequestCheckProblem.Unexpected },
        { "hello", "", 0, PullRequestCheckProblem.Unexpected },
        { "hello", "", 1, PullRequestCheckProblem.Unexpected },
        { Response("200 OK", "<html>"), "", 0, PullRequestCheckProblem.Unexpected },
        { Response("200 OK", "[]"), "", 0, PullRequestCheckProblem.Unexpected },
        { Response("200 OK", "{}"), "", 0, PullRequestCheckProblem.Unexpected },
        { Response("200 OK", """{"state":"asleep","draft":false,"merged":false}"""), "", 0, PullRequestCheckProblem.Unexpected },
        { Response("200 OK", """{"state":1,"draft":false,"merged":false}"""), "", 0, PullRequestCheckProblem.Unexpected },
        { Response("200 OK", """{"state":"open","draft":"no","merged":false}"""), "", 0, PullRequestCheckProblem.Unexpected },
        { PullRequest("closed", merged: true).Replace(Commit, "main", StringComparison.Ordinal), "", 0, PullRequestCheckProblem.Unexpected },
        { PullRequest("closed", merged: true).Replace("2026-12-30T13:39:17Z", "today", StringComparison.Ordinal), "", 0, PullRequestCheckProblem.Unexpected },
    };

    [Theory]
    [MemberData(nameof(Problems))]
    public async Task Anything_else_stops_the_check(string output, string error, int exitCode, PullRequestCheckProblem expected)
    {
        var report = await ReadAsync(new ProgramResult(exitCode, output, error));

        Assert.Equal(new PullRequestReportRequest { Problem = expected }, report);
    }

    [Fact]
    public async Task A_program_that_does_not_end_is_an_unexpected_answer() =>
        Assert.Equal(PullRequestCheckProblem.Unexpected, (await ReadAsync(null)).Problem);

    [Fact]
    public async Task A_problem_discards_what_was_already_read()
    {
        var reader = new GitHubReader((args, _) => Task.FromResult<ProgramResult?>(args[^1].EndsWith("/3", StringComparison.Ordinal)
            ? new ProgramResult(1, "", "error connecting") : new ProgramResult(0, PullRequest("open"), "")));

        var report = await reader.ReadAsync([.. Enumerable.Range(1, 9).Select(n => Linked(n))], TestContext.Current.CancellationToken);

        Assert.Equal(new PullRequestReportRequest { Problem = PullRequestCheckProblem.Unreachable }, report);
    }

    [Fact]
    public async Task All_are_read_in_order_and_at_most_four_at_once()
    {
        var (running, most, gate) = (0, 0, new Lock());
        var reader = new GitHubReader(async (_, ct) =>
        {
            lock (gate)
            {
                most = Math.Max(most, ++running);
            }
            await Task.Delay(20, ct);
            lock (gate)
            {
                running--;
            }
            return new ProgramResult(0, PullRequest("open"), "");
        });

        var report = await reader.ReadAsync([.. Enumerable.Range(1, 10).Select(n => Linked(n))], TestContext.Current.CancellationToken);

        Assert.Equal(Enumerable.Range(1, 10).Select(n => "id" + n), report.Results!.Select(r => r.Id));
        Assert.InRange(most, 2, GitHubReader.MaxAtOnce);
    }

    [Fact]
    public async Task The_address_decides_what_is_asked_and_only_github_is()
    {
        var asked = new List<string>();
        var reader = new GitHubReader((args, _) =>
        {
            asked.Add(string.Join(' ', args));
            return Task.FromResult<ProgramResult?>(new ProgramResult(0, PullRequest("open"), ""));
        });

        // The parts sent by the server are not used: only an address that passes the rules gets to the program.
        await reader.ReadAsync([Linked(7) with { Repository = "../../user", Number = 1 }], TestContext.Current.CancellationToken);
        await Assert.ThrowsAnyAsync<Exception>(() => reader.ReadAsync([Linked(8, "https://github.com/../user/pull/")], TestContext.Current.CancellationToken));
        var elsewhere = await reader.ReadAsync([Linked(9, "https://git.example.org/o/r/pull/")], TestContext.Current.CancellationToken);

        Assert.Equal(["api -i --hostname github.com repos/o/r/pulls/7"], asked);
        Assert.Empty(elsewhere.Results!);
    }
}
