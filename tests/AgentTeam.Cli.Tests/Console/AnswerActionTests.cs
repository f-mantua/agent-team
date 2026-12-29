using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>006 T017/T018: the question text fetched for the console, and y/n answers (FR-005).</summary>
public sealed class AnswerActionTests : IAsyncLifetime
{
    static readonly DateTimeOffset T0 = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);

    CliHarness h = null!;
    KnownProject project = null!;
    readonly CountingHandler counting = new();

    public async ValueTask InitializeAsync()
    {
        h = await CliHarness.StartAsync();
        var pid = await h.SetupProjectAsync();
        await h.JoinAsync("be-dev");
        project = new KnownProject(pid, "shop", h.Dirs.Project, "http://127.0.0.1:5199", T0);
        counting.InnerHandler = h.Handler;
    }

    public async ValueTask DisposeAsync()
    {
        counting.Dispose();
        await h.DisposeAsync();
    }

    sealed class CountingHandler : DelegatingHandler
    {
        public int Gets;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Get)
            {
                Interlocked.Increment(ref Gets);
            }
            return base.SendAsync(request, ct);
        }
    }

    CliEnvironment Env() => h.Environment() with { HttpHandler = counting };

    async Task<string> AskAsync(string body)
    {
        var res = await h.RunAsync("--as", "be-dev", "send", "human", body, "--type", "question", "--json");
        return res.Json<MessageDto>().Id;
    }

    RunnerFiles Pending(string? questionId, IReadOnlyList<string>? expired = null)
    {
        var files = RunnerFiles.For(h.Dirs.DataDir, project.ProjectId, "be-dev");
        files.EnsureDirectory();
        files.WritePermission(new PendingPermission(questionId, "Bash", T0, expired));
        return files;
    }

    PendingQuestion Question(string id) => new(project.ProjectId, "be-dev", id, "Bash", null, T0, T0.AddMinutes(15));

    async Task<List<MessageDto>> BeDevInboxAsync()
    {
        var res = await h.RunAsync("--as", "be-dev", "inbox", "--json");
        return res.Json<List<MessageDto>>();
    }

    // ---- request text -------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_request_is_the_question_body_escaped_on_one_line_fetched_once_per_id()
    {
        var id = await AskAsync("Bash: rm -rf build\n\u001b[31mred");
        var requests = new QuestionRequests(Env());

        var first = await requests.GetAsync(project, id, TestContext.Current.CancellationToken);
        var gets = counting.Gets;
        var second = await requests.GetAsync(project, id, TestContext.Current.CancellationToken);

        Assert.Equal(ConsoleText.SafeOneLine("Bash: rm -rf build\n\u001b[31mred"), first);
        Assert.DoesNotContain('\u001b', first!);
        Assert.Equal(first, second);
        Assert.Equal(gets, counting.Gets);
    }

    [Fact]
    public async Task With_the_server_offline_there_is_no_request_and_it_is_tried_again_later()
    {
        var id = await AskAsync("Bash: dotnet test");
        var offline = new KnownProject(project.ProjectId, "shop", h.Dirs.Project,
            $"http://127.0.0.1:{WaitCommandTests.ClosedPort()}", T0);
        var requests = new QuestionRequests(Env() with { HttpHandler = null, ConnectTimeout = TimeSpan.FromSeconds(1) });

        Assert.Null(await requests.GetAsync(offline, id, TestContext.Current.CancellationToken));

        var online = new QuestionRequests(Env());
        Assert.Equal("Bash: dotnet test", await online.GetAsync(project, id, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Without_a_human_token_there_is_no_request()
    {
        var id = await AskAsync("Bash: dotnet test");
        var stranger = project with { ProjectId = "01JZZZZZZZZZZZZZZZZZZZZZZZ" };

        Assert.Null(await new QuestionRequests(Env()).GetAsync(stranger, id, TestContext.Current.CancellationToken));
    }

    // ---- answers ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(true, "yes")]
    [InlineData(false, "no")]
    public async Task Y_and_n_answer_the_question_as_human_like_team_answer(bool yes, string body)
    {
        var id = await AskAsync("Bash: dotnet test");
        Pending(id);

        var result = await new ConsoleActions(Env()).AnswerAsync(project, Question(id), yes, TestContext.Current.CancellationToken);

        Assert.True(result.Ok, result.Text);
        Assert.Equal($"Answered {body} to be-dev (Bash).", result.Text);
        var answer = Assert.Single(await BeDevInboxAsync(), m => m.Type == MessageType.Answer);
        Assert.Equal(("human", body, id), (answer.From, answer.Body, answer.ReplyTo));
    }

    [Fact]
    public async Task A_question_the_runner_no_longer_waits_on_is_not_answered()
    {
        var id = await AskAsync("Bash: dotnet test");
        Pending("another-question");

        var result = await new ConsoleActions(Env()).AnswerAsync(project, Question(id), true, TestContext.Current.CancellationToken);

        Assert.False(result.Ok);
        Assert.Contains("no longer pending", result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(await BeDevInboxAsync(), m => m.Type == MessageType.Answer);
    }

    [Fact]
    public async Task An_expired_or_cleared_question_is_not_answered()
    {
        var id = await AskAsync("Bash: dotnet test");
        var files = Pending(id, expired: [id]);
        var actions = new ConsoleActions(Env());

        var expired = await actions.AnswerAsync(project, Question(id), true, TestContext.Current.CancellationToken);
        files.ClearPermission();
        var cleared = await actions.AnswerAsync(project, Question(id), true, TestContext.Current.CancellationToken);

        Assert.Contains("no longer pending", expired.Text, StringComparison.Ordinal);
        Assert.Contains("no longer pending", cleared.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(await BeDevInboxAsync(), m => m.Type == MessageType.Answer);
    }

    // ---- 010 T024: the block key ----------------------------------------------------------------------------------

    async Task<UndoWindow> ApprovedAsync()
    {
        await h.JoinAsync("tl", "lead");
        Assert.Equal(0, (await h.RunAsync("--as", "tl", "busy")).ExitCode);
        using var api = Client.TeamApiClient.Create(h.Environment(), project.Server, new CredentialStore(h.Dirs.DataDir).Get(project.ProjectId, "be-dev"));
        var p = await api.CreatePermissionAsync(project.ProjectId, new CreatePermissionRequest
        {
            Tool = "Bash", Request = "tool \"Bash\", input command=\"make\", in \"/w\"", Route = PermissionRoute.Lead, Reason = "not in the rules", UndoSeconds = 60,
        }, TestContext.Current.CancellationToken);
        var res = await h.RunAsync("--as", "tl", "permission", "approve", p.Id, "--reason", "needed", "--json");
        return new UndoWindow(project.ProjectId, res.Json<PermissionDto>());
    }

    async Task<PermissionDto> StateAsync() =>
        Assert.Single((await h.RunAsync("--as", "human", "permission", "list", "--all", "--json")).Json<List<PermissionDto>>());

    [Fact]
    public async Task B_blocks_the_approval_as_human_and_a_second_one_is_told_it_is_closed()
    {
        var window = await ApprovedAsync();
        var actions = new ConsoleActions(Env());

        var first = await actions.BlockAsync(project, window, TestContext.Current.CancellationToken);
        var second = await actions.BlockAsync(project, window, TestContext.Current.CancellationToken);

        Assert.Equal(new ActionResult(true, "Blocked be-dev (Bash): the action will not run."), first);
        Assert.Equal(PermissionState.Blocked, (await StateAsync()).State);
        Assert.False(second.Ok);
        Assert.Equal("Not blocked: This request is already blocked.", second.Text);
    }

    [Fact]
    public async Task A_block_that_cannot_be_sent_is_a_failed_result()
    {
        var window = await ApprovedAsync();
        var actions = new ConsoleActions(Env());

        var stranger = await actions.BlockAsync(project with { ProjectId = "01JZZZZZZZZZZZZZZZZZZZZZZZ" }, window, TestContext.Current.CancellationToken);

        Assert.False(stranger.Ok);
        Assert.StartsWith("Not blocked: no human token", stranger.Text, StringComparison.Ordinal);
        Assert.Equal(PermissionState.Undo, (await StateAsync()).State);
    }

    [Fact]
    public async Task A_server_error_is_a_failed_result_not_an_exception()
    {
        var id = await AskAsync("Bash: dotnet test");
        Pending(id);
        var offline = project with { Server = $"http://127.0.0.1:{WaitCommandTests.ClosedPort()}" };
        var actions = new ConsoleActions(Env() with { HttpHandler = null, ConnectTimeout = TimeSpan.FromSeconds(1) });

        var result = await actions.AnswerAsync(offline, Question(id), true, TestContext.Current.CancellationToken);

        Assert.False(result.Ok);
        Assert.StartsWith("Not answered: ", result.Text, StringComparison.Ordinal);
    }
}
