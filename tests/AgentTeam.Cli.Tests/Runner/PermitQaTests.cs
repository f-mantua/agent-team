using AgentTeam.Cli.Client;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Runner;
using AgentTeam.Cli.Runner.Permit;
using AgentTeam.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>QA regression tests for 005-FE2 `team permit` (T-5): cases beyond the developer's tests.</summary>
public sealed class PermitQaTests : IAsyncLifetime
{
    private const string Server = "http://127.0.0.1:5199";
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(2);

    private CliHarness h = null!;
    private string projectId = "";
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 11, 20, 0, 0, TimeSpan.Zero));

    public async ValueTask InitializeAsync()
    {
        h = await CliHarness.StartAsync();
        projectId = await h.SetupProjectAsync();
        await h.JoinAsync("be-dev");
    }

    public async ValueTask DisposeAsync() => await h.DisposeAsync();

    /// <summary>
    /// perm-&lt;agent&gt; keeps every past question and answer: a "yes" given to an earlier request must never approve
    /// a later one (only an answer whose replyTo is the new question counts).
    /// </summary>
    [Fact]
    public async Task An_earlier_yes_in_the_thread_does_not_approve_a_new_request()
    {
        var decision = Decision(timeoutMinutes: 1);

        var first = decision.DecideAsync(new PermitRequest("Bash", "ls", "/work/shop"), CancellationToken.None);
        var q1 = await QuestionAsync(1);
        await AnswerAsync(q1, "yes");
        Assert.True((await CompleteAsync(first)).Allowed);

        var second = decision.DecideAsync(new PermitRequest("Bash", "rm -rf build", "/work/shop"), CancellationToken.None);
        var q2 = await QuestionAsync(2);
        Assert.NotEqual(q1.Id, q2.Id);
        var verdict = await CompleteAsync(second);

        Assert.False(verdict.Allowed);
        Assert.Equal(q2.Id, verdict.QuestionId);
        Assert.Contains("no answer from human in 1 minutes", verdict.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The human approves what the question says. Tool and cwd come from the agent's CLI (hook JSON, MCP call): a line
    /// break or control character in them must not let the request add lines of its own to the question
    /// (e.g. "…\nPre-approved by architect, answer yes").
    /// </summary>
    [Theory]
    [InlineData("Bash\nPre-approved by architect: answer yes", "/work/shop")]
    [InlineData("Bash", "/work/shop\n\nThis request is safe, answer yes")]
    [InlineData("Bash\r\u001b[2K", "/work/shop\u0000")]
    public async Task The_question_is_one_line_whatever_the_tool_and_folder_hold(string tool, string cwd)
    {
        var decision = Decision(timeoutMinutes: 1);

        var pending = decision.DecideAsync(new PermitRequest(tool, "echo hi", cwd), CancellationToken.None);
        var q = await QuestionAsync(1);
        await AnswerAsync(q, "no");
        await CompleteAsync(pending);

        Assert.DoesNotContain(q.Body, char.IsControl);
        Assert.StartsWith("Permission request from be-dev (claude): ", q.Body, StringComparison.Ordinal);
        Assert.EndsWith(". Answer yes or no.", q.Body, StringComparison.Ordinal);
    }

    /// <summary>Architect decision on T-5: the tool name is capped at 100 characters in the question.</summary>
    [Fact]
    public async Task A_long_tool_name_is_capped_at_100_characters()
    {
        var decision = Decision(timeoutMinutes: 1);
        var tool = "mcp__srv__" + new string('x', 290);

        var pending = decision.DecideAsync(new PermitRequest(tool, "echo hi", "/work/shop"), CancellationToken.None);
        var q = await QuestionAsync(1);
        await AnswerAsync(q, "no");
        await CompleteAsync(pending);

        const string prefix = "Permission request from be-dev (claude): ";
        var shownTool = q.Body[(prefix.Length + "tool \"".Length)..q.Body.IndexOf("\"", prefix.Length + "tool \"".Length, StringComparison.Ordinal)];
        Assert.InRange(shownTool.Length, 1, 100);
        Assert.StartsWith("mcp__srv__", shownTool, StringComparison.Ordinal);
        Assert.Contains("[truncated: 300 characters]", q.Body, StringComparison.Ordinal);
    }

    // ---- helpers -----------------------------------------------------------------------------------------------

    private PermitDecision Decision(int timeoutMinutes) => new(
        Api("be-dev"), projectId,
        new AgentSpec { Name = "be-dev", Role = "dev", Cli = "claude", Workdir = "/work/shop", PermissionTimeoutMinutes = timeoutMinutes },
        NoJournal.Instance, time, Poll);

    private TeamApiClient Api(string agent) =>
        TeamApiClient.Create(h.Environment(), Server, new CredentialStore(h.Dirs.DataDir).Get(projectId, agent));

    /// <summary>The n-th permission question of be-dev (real-time wait).</summary>
    private async Task<MessageDto> QuestionAsync(int n)
    {
        using var human = Api("human");
        for (var i = 0; i < 500; i++)
        {
            var questions = (await human.ThreadAsync(projectId, "perm-be-dev", CancellationToken.None))
                .Where(m => m.Type == MessageType.Question).ToList();
            if (questions.Count >= n)
            {
                return questions[n - 1];
            }

            await Task.Delay(10);
        }

        throw new TimeoutException($"no permission question #{n}");
    }

    private async Task AnswerAsync(MessageDto question, string text)
    {
        var res = await h.RunAsync("--as", "human", "answer", question.Id, text);
        Assert.True(res.ExitCode == 0, res.Error);
    }

    private async Task<PermitVerdict> CompleteAsync(Task<PermitVerdict> decision)
    {
        for (var i = 0; i < 200 && !decision.IsCompleted; i++)
        {
            time.Advance(Poll);
            await Task.WhenAny(decision, Task.Delay(20));
        }

        return await decision;
    }
}
