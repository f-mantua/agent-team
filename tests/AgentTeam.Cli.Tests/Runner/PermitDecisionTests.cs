using AgentTeam.Cli.Client;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Runner;
using AgentTeam.Cli.Runner.Permit;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>The shared decision procedure of `team permit` (specs/005 contracts/permit.md): ask human, wait, verdict.</summary>
public class PermitDecisionTests
{
    const string Server = "http://127.0.0.1:5199";
    static readonly TimeSpan Poll = TimeSpan.FromSeconds(2);

    /// <summary>Records what permit writes in the runner folder: permission.json and log events.</summary>
    sealed class FakeJournal : IPermitJournal
    {
        public List<string> Calls { get; } = [];
        readonly TaskCompletionSource pendingRecorded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task WaitForPendingAsync() =>
            pendingRecorded.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        public PendingQuestion? Pending { get; private set; }
        public List<(string Event, IReadOnlyDictionary<string, string?> Fields)> Events { get; } = [];

        public void QuestionPending(PendingQuestion pending)
        {
            Pending = pending;
            Calls.Add("pending");
            pendingRecorded.TrySetResult();
        }

        public void QuestionExpired(string questionId) => Calls.Add("expired:" + questionId);

        public void QuestionClosed(string questionId)
        {
            Pending = null;
            Calls.Add("closed:" + questionId);
        }

        public void Log(string name, IReadOnlyDictionary<string, string?> fields)
        {
            Events.Add((name, fields));
            Calls.Add("log:" + name);
        }
    }

    sealed class Fixture : IAsyncDisposable
    {
        public required CliHarness H { get; init; }
        public required string ProjectId { get; init; }
        // The test server runs on the real clock and refuses a question that expires in the past (007): start from now.
        public RecordingClock Time { get; } = new(DateTimeOffset.UtcNow);
        public FakeJournal Journal { get; } = new();

        public TeamApiClient Api(string agent) =>
            TeamApiClient.Create(H.Environment(), Server, new CredentialStore(H.Dirs.DataDir).Get(ProjectId, agent));

        public PermitDecision Decision(AgentSpec agent) => new(Api(agent.Name), ProjectId, agent, Journal, Time, Poll);

        /// <summary>A decision whose HTTP calls go through <paramref name="gate"/> (to hold some of them).</summary>
        public PermitDecision Decision(AgentSpec agent, Gate gate)
        {
            gate.InnerHandler = H.Environment().HttpHandler!;
            var api = TeamApiClient.Create(H.Environment() with { HttpHandler = gate }, Server,
                new CredentialStore(H.Dirs.DataDir).Get(ProjectId, agent.Name));
            return new PermitDecision(api, ProjectId, agent, Journal, Time, Poll);
        }

        /// <summary>Waits (real time) for the permission question in thread perm-&lt;agent&gt;.</summary>
        public async Task<List<MessageDto>> ThreadAsync(string agent = "be-dev")
        {
            using var human = Api("human");
            return await human.ThreadAsync(ProjectId, $"perm-{agent}", CancellationToken.None);
        }

        public async Task<MessageDto> QuestionAsync(string agent = "be-dev")
        {
            using var human = Api("human");
            for (var i = 0; i < 500; i++)
            {
                var thread = await human.ThreadAsync(ProjectId, $"perm-{agent}", CancellationToken.None);
                if (thread.FirstOrDefault(m => m.Type == MessageType.Question) is { } q)
                    return q;
                await Task.Delay(10);
            }
            throw new TimeoutException("no permission question");
        }

        public async Task AnswerAsync(string from, MessageDto question, string text)
        {
            var res = await H.RunAsync("--as", from, "answer", question.Id, text);
            Assert.True(res.ExitCode == 0, res.Error);
        }

        /// <summary>Moves fake time past one poll, so the decision checks the thread again.</summary>
        public void Tick() => Time.Advance(Poll);

        public async ValueTask DisposeAsync() => await H.DisposeAsync();
    }

    /// <summary>Holds the requests <see cref="Hold"/> matches until their cancellation; lets the others through.</summary>
    sealed class Gate : DelegatingHandler
    {
        public Func<HttpRequestMessage, bool> Hold { get; set; } = _ => false;
        public int Held;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Hold(request))
            {
                Interlocked.Increment(ref Held);
                await Task.Delay(Timeout.Infinite, ct);
            }
            return await base.SendAsync(request, ct);
        }
    }

    static async Task<Fixture> StartAsync()
    {
        var h = await CliHarness.StartAsync();
        var pid = await h.SetupProjectAsync();
        await h.JoinAsync("be-dev");
        await h.JoinAsync("tester", "tester");
        return new Fixture { H = h, ProjectId = pid };
    }

    static AgentSpec Agent(int timeoutMinutes = 15) => new()
    {
        Name = "be-dev",
        Role = "dev",
        Cli = "claude",
        Workdir = "/work/shop",
        PermissionTimeoutMinutes = timeoutMinutes,
    };

    /// <summary>A request with one input field "arguments" (T-17: PermitRequest always carries its fields).</summary>
    static PermitRequest Request(string tool, string arguments, string cwd) => new(tool, [new("arguments", arguments)], cwd);

    static readonly PermitRequest Rm = Request("Bash", "rm a.txt", "/work/shop");

    [Fact]
    public void A_question_shows_supplementary_format_characters_as_escapes()
    {
        // PR #15 review 1: tag characters would smuggle invisible text into the command human approves.
        Assert.Equal("\"rm x\\udb40\\udc41\\udb40\\udc7f 😀\"", PermitDecision.Quote("rm x\U000E0041\U000E007F 😀", 100));
    }

    /// <summary>Ticks fake time until the decision completes (each tick lets it poll the thread once).</summary>
    static async Task<PermitVerdict> CompleteAsync(Fixture f, Task<PermitVerdict> decision)
    {
        for (var i = 0; i < 200 && !decision.IsCompleted; i++)
        {
            f.Tick();
            await Task.WhenAny(decision, Task.Delay(20));
        }
        return await decision;
    }

    [Fact]
    public async Task Asks_human_a_question_in_the_permission_thread()
    {
        await using var f = await StartAsync();

        var decision = f.Decision(Agent()).DecideAsync(Rm, CancellationToken.None);
        var q = await f.QuestionAsync();

        Assert.Equal("be-dev@default", q.From);
        Assert.Equal(["human"], q.To);
        Assert.Equal("perm-be-dev", q.Thread);
        Assert.Equal("Permission request from be-dev (claude). Answer yes or no. The request, all of the last line, as the agent wrote it:\ntool \"Bash\", input arguments=\"rm a.txt\", in \"/work/shop\"", q.Body);
        await f.AnswerAsync("human", q, "no");
        await CompleteAsync(f, decision);
    }

    [Theory]
    [InlineData(15)]
    [InlineData(1)]
    [InlineData(60)]
    public async Task The_question_expires_when_permit_gives_up_waiting(int timeoutMinutes)
    {
        // 007 T014: the board counts down to it and refuses an answer after it.
        await using var f = await StartAsync();
        var asked = f.Time.GetUtcNow();

        var decision = f.Decision(Agent(timeoutMinutes)).DecideAsync(Rm, CancellationToken.None);
        var q = await f.QuestionAsync();

        Assert.Equal(asked.AddMinutes(timeoutMinutes), q.ExpiresAt);
        await f.AnswerAsync("human", q, "no");
        await CompleteAsync(f, decision);
    }

    [Theory]
    [InlineData("yes")]
    [InlineData("y")]
    [InlineData("si")]
    [InlineData("Sì.")]
    [InlineData("OK!")]
    [InlineData("  yes.  ")]
    public async Task Yes_words_from_human_allow(string answer)
    {
        await using var f = await StartAsync();

        var decision = f.Decision(Agent()).DecideAsync(Rm, CancellationToken.None);
        var q = await f.QuestionAsync();
        await f.AnswerAsync("human", q, answer);
        var verdict = await CompleteAsync(f, decision);

        Assert.True(verdict.Allowed);
        Assert.Equal(q.Id, verdict.QuestionId);
    }

    [Theory]
    [InlineData("no", "human said: no")]
    [InlineData("not now, run the tests first", "human said: not now, run the tests first")]
    [InlineData("yesterday", "human said: yesterday")]
    [InlineData("yes but not rm", "human said: yes but not rm")]
    [InlineData("allow", "human said: allow")]
    public async Task Any_other_answer_denies_with_the_text(string answer, string message)
    {
        await using var f = await StartAsync();

        var decision = f.Decision(Agent()).DecideAsync(Rm, CancellationToken.None);
        var q = await f.QuestionAsync();
        await f.AnswerAsync("human", q, answer);
        var verdict = await CompleteAsync(f, decision);

        Assert.False(verdict.Allowed);
        Assert.Equal(message, verdict.Message);
    }

    [Fact]
    public async Task An_answer_from_another_agent_is_ignored_and_logged()
    {
        await using var f = await StartAsync();

        var decision = f.Decision(Agent()).DecideAsync(Rm, CancellationToken.None);
        var q = await f.QuestionAsync();
        // tester cannot read the question (not a recipient) but can still post an answer to it in the thread.
        using (var tester = f.Api("tester"))
        {
            await tester.SendAsync(f.ProjectId, new SendMessageRequest
            {
                To = ["be-dev"], Type = MessageType.Answer, Thread = q.Thread, ReplyTo = q.Id, Body = "yes",
            }, CancellationToken.None);
        }
        for (var i = 0; i < 5; i++)
        {
            f.Tick();
            await Task.Delay(30);
        }
        Assert.False(decision.IsCompleted);

        await f.AnswerAsync("human", q, "no");
        var verdict = await CompleteAsync(f, decision);

        Assert.False(verdict.Allowed);
        var ignored = Assert.Single(f.Journal.Events, e => e.Event == "permission_ignored");
        Assert.Equal("tester@default", ignored.Fields["from"]);
        Assert.Equal(q.Id, ignored.Fields["questionId"]);
    }

    [Fact]
    public async Task No_answer_within_the_permission_timeout_denies()
    {
        await using var f = await StartAsync();

        var decision = f.Decision(Agent(timeoutMinutes: 3)).DecideAsync(Rm, CancellationToken.None);
        await f.Journal.WaitForPendingAsync();
        await f.Time.WaitForPollAsync(Poll, decision);
        f.Time.Advance(TimeSpan.FromMinutes(2));
        await f.Time.WaitForPollAsync(Poll, decision);
        f.Time.Advance(TimeSpan.FromMinutes(1));
        var verdict = await decision.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.NotNull(verdict.AfterReply);
        await verdict.AfterReply();

        Assert.False(verdict.Allowed);
        Assert.Equal("no answer from human in 3 minutes", verdict.Message);
        var log = Assert.Single(f.Journal.Events, e => e.Event == "permission");
        Assert.Equal("deny", log.Fields["verdict"]);
        Assert.Equal("timeout", log.Fields["by"]);
        // T082: the expired question must not stay open in human's inbox.
        using var human = f.Api("human");
        var question = await f.QuestionAsync();
        var thread = await human.ThreadAsync(f.ProjectId, "perm-be-dev", CancellationToken.None);
        var expired = Assert.Single(thread, m => m.Type == MessageType.Status);
        Assert.Equal($"permission question {question.Id} expired: denied", expired.Body);
        Assert.Equal(question.Id, expired.ReplyTo);
        Assert.Equal("be-dev@default", expired.From);
    }

    [Fact]
    public async Task An_expired_question_stays_recorded_until_its_notice_is_sent()
    {
        // T-14 (review 12): the notice runs after the reply; if the process exits first, the runner must still know.
        await using var f = await StartAsync();

        var decision = f.Decision(Agent(timeoutMinutes: 3)).DecideAsync(Rm, CancellationToken.None);
        var question = await f.QuestionAsync();
        await f.Journal.WaitForPendingAsync();
        f.Time.Advance(TimeSpan.FromMinutes(3));
        var verdict = await CompleteAsync(f, decision);

        Assert.Equal(["pending", "log:permission", $"expired:{question.Id}"], f.Journal.Calls);
        await verdict.AfterReply!();
        Assert.Equal($"closed:{question.Id}", f.Journal.Calls[^1]);
    }

    [Fact]
    public async Task An_expired_notice_that_could_not_be_sent_leaves_the_question_recorded()
    {
        await using var f = await StartAsync();
        var gate = new Gate { Hold = r => r.Method == HttpMethod.Post && r.Content!.ReadAsStringAsync().Result.Contains("expired", StringComparison.Ordinal) };

        var decision = f.Decision(Agent(timeoutMinutes: 3), gate).DecideAsync(Rm, CancellationToken.None);
        var question = await f.QuestionAsync();
        await f.Journal.WaitForPendingAsync();
        f.Time.Advance(TimeSpan.FromMinutes(3));
        var verdict = await CompleteAsync(f, decision);
        var notice = verdict.AfterReply!();
        for (var i = 0; i < 200 && gate.Held == 0; i++)
            await Task.Delay(10);
        f.Time.Advance(TimeSpan.FromSeconds(5));
        await notice.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal($"expired:{question.Id}", f.Journal.Calls[^1]);
    }

    [Fact]
    public async Task Waiting_for_human_reads_only_the_replies_to_the_question()
    {
        // T-14 (review 9): perm-<agent> grows with every permission ever asked; the poll asks for the replies only.
        await using var f = await StartAsync();
        var reads = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var gate = new Gate { Hold = r => { if (r.Method == HttpMethod.Get) reads.Enqueue(r.RequestUri!.PathAndQuery); return false; } };

        var decision = f.Decision(Agent(), gate).DecideAsync(Rm, CancellationToken.None);
        var q = await f.QuestionAsync();
        await f.AnswerAsync("human", q, "yes");
        var verdict = await CompleteAsync(f, decision);

        Assert.True(verdict.Allowed);
        var threadReads = reads.Where(p => p.Contains("/threads/", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(threadReads);
        Assert.All(threadReads, p => Assert.EndsWith($"/threads/perm-be-dev?replyTo={q.Id}", p, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_thread_read_that_hangs_does_not_delay_the_timeout_deny()
    {
        // PR #14 second review (item 1): polling and its HTTP calls are cut at the deadline.
        await using var f = await StartAsync();
        var gate = new Gate { Hold = r => r.Method == HttpMethod.Get && r.RequestUri!.AbsolutePath.Contains("/threads/", StringComparison.Ordinal) };

        var decision = f.Decision(Agent(timeoutMinutes: 3), gate).DecideAsync(Rm, CancellationToken.None);
        await f.QuestionAsync();
        for (var i = 0; i < 200 && gate.Held == 0; i++)
            await Task.Delay(10);
        Assert.True(gate.Held > 0, "the thread read should be held");
        f.Time.Advance(TimeSpan.FromMinutes(3));
        var verdict = await decision.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(verdict.Allowed);
        Assert.Equal("no answer from human in 3 minutes", verdict.Message);
    }

    [Fact]
    public async Task The_expired_notice_is_sent_after_the_deny_is_returned_and_is_bounded()
    {
        // PR #14 second review (item 1): the notice never delays the verdict; it gets 5 s after the reply.
        await using var f = await StartAsync();
        var gate = new Gate { Hold = r => r.Method == HttpMethod.Post && r.Content!.ReadAsStringAsync().Result.Contains("expired", StringComparison.Ordinal) };

        var decision = f.Decision(Agent(timeoutMinutes: 3), gate).DecideAsync(Rm, CancellationToken.None);
        await f.QuestionAsync();
        // The server has the question before SendAsync returns: advancing the clock in between cancels the send and
        // takes the no-question path (no notice). Wait until the decision holds the question (QA, T-12).
        await f.Journal.WaitForPendingAsync();
        Assert.NotNull(f.Journal.Pending);
        f.Time.Advance(TimeSpan.FromMinutes(3));
        var verdict = await CompleteAsync(f, decision);

        Assert.False(verdict.Allowed);
        Assert.Equal(0, gate.Held);
        Assert.NotNull(verdict.AfterReply);
        var notice = verdict.AfterReply!();
        for (var i = 0; i < 200 && gate.Held == 0; i++)
            await Task.Delay(10);
        Assert.False(notice.IsCompleted);
        f.Time.Advance(TimeSpan.FromSeconds(5));
        await notice.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Permission_file_is_written_while_pending_then_removed_and_the_verdict_logged()
    {
        await using var f = await StartAsync();

        var decision = f.Decision(Agent()).DecideAsync(Rm, CancellationToken.None);
        var q = await f.QuestionAsync();
        await f.Journal.WaitForPendingAsync();

        Assert.Equal(new PendingQuestion(q.Id, "Bash", f.Time.GetUtcNow()), f.Journal.Pending);

        await f.AnswerAsync("human", q, "yes");
        await CompleteAsync(f, decision);

        Assert.Null(f.Journal.Pending);
        Assert.Equal(["pending", "log:permission", $"closed:{q.Id}"], f.Journal.Calls);
        var log = f.Journal.Events.Single().Fields;
        Assert.Equal(q.Id, log["questionId"]);
        Assert.Equal("allow", log["verdict"]);
        Assert.Equal("human", log["by"]);
    }

    [Fact]
    public async Task Arguments_up_to_the_field_limit_are_shown_whole_on_one_line()
    {
        // HOTFIX-005 (4): shown whole up to 2000 characters (longer: denied without asking, tested above).
        await using var f = await StartAsync();
        var args = "echo " + new string('x', 1980) + "\n && ls";

        var decision = f.Decision(Agent()).DecideAsync(Request("Bash", args, "/w"), CancellationToken.None);
        var q = await f.QuestionAsync();

        Assert.Equal($"Permission request from be-dev (claude). Answer yes or no. The request, all of the last line, as the agent wrote it:\ntool \"Bash\", input arguments=\"echo {new string('x', 1980)}\\n && ls\", in \"/w\"", q.Body);
        Assert.DoesNotContain("truncated", q.Body, StringComparison.Ordinal);
        await f.AnswerAsync("human", q, "no");
        await CompleteAsync(f, decision);
    }

    [Fact]
    public async Task Two_commands_stay_two_commands_and_spaces_are_kept()
    {
        // PR #14 item 3: flattening showed 'echo safe rm important.txt' for two commands.
        await using var f = await StartAsync();

        var decision = f.Decision(Agent()).DecideAsync(Request("Bash", "echo safe\nrm  important.txt \"x\\y\"", "/w"), CancellationToken.None);
        var q = await f.QuestionAsync();

        Assert.Contains("input arguments=\"echo safe\\nrm  important.txt \\\"x\\\\y\\\"\"", q.Body, StringComparison.Ordinal);
        await f.AnswerAsync("human", q, "no");
        await CompleteAsync(f, decision);
    }

    [Fact]
    public async Task A_yes_read_after_the_permission_timeout_is_a_timeout_deny()
    {
        // PR #14 item 2: the deadline is checked before an answer is accepted.
        await using var f = await StartAsync();

        var decision = f.Decision(Agent(timeoutMinutes: 3)).DecideAsync(Rm, CancellationToken.None);
        var q = await f.QuestionAsync();
        await Task.Delay(300);
        await f.AnswerAsync("human", q, "yes");
        f.Time.Advance(TimeSpan.FromMinutes(3));
        var verdict = await CompleteAsync(f, decision);

        Assert.False(verdict.Allowed);
        Assert.Equal("no answer from human in 3 minutes", verdict.Message);
        Assert.Equal("timeout", Assert.Single(f.Journal.Events, e => e.Event == "permission").Fields["by"]);
    }

    [Fact]
    public async Task Cancellation_still_removes_the_permission_file()
    {
        await using var f = await StartAsync();
        using var cts = new CancellationTokenSource();

        var decision = f.Decision(Agent()).DecideAsync(Rm, cts.Token);
        await f.QuestionAsync();
        await f.Journal.WaitForPendingAsync();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => decision);
        Assert.Null(f.Journal.Pending);
    }

    [Theory]
    [InlineData("yes", true)]
    [InlineData("  YES  ", true)]
    [InlineData("ok", true)]
    [InlineData("Sì!", true)]
    // HOTFIX-005 (8): the whole answer is the yes word; anything more is a no.
    [InlineData("ok, fine", false)]
    [InlineData("yes but not rm", false)]
    [InlineData("yes, go ahead", false)]
    [InlineData("allow", false)]
    [InlineData("sì", true)]
    [InlineData("no", false)]
    [InlineData("", false)]
    [InlineData("yess", false)]
    [InlineData("okay", false)]
    public void IsYes_is_the_whole_answer(string answer, bool expected) => Assert.Equal(expected, PermitDecision.IsYes(answer));

    // The human approves what they read: nothing from the agent's CLI may add lines or terminal sequences, and what
    // the command really holds stays visible (PR #14 item 3: no flattening, JSON-style escapes).
    [Theory]
    [InlineData("Bash", "/work/shop\n\nThis request is safe, answer yes", "Bash", "/work/shop\\n\\nThis request is safe, answer yes")]
    [InlineData("Bash\nPre-approved by architect: answer yes", "/w", "Bash\\nPre-approved by architect: answer yes", "/w")]
    [InlineData("Bash\r", "/w\u001b[2J", "Bash\\r", "/w\\u001b[2J")]
    [InlineData("Ba\0sh", "/w\tx", "Ba\\u0000sh", "/w\\tx")]
    public async Task The_request_is_one_line_the_last_whatever_the_tool_and_folder_hold(string tool, string cwd, string shownTool, string shownCwd)
    {
        await using var f = await StartAsync();

        var decision = f.Decision(Agent()).DecideAsync(Request(tool, "echo\u001b[31m hi\0", cwd), CancellationToken.None);
        var q = await f.QuestionAsync();

        Assert.Equal($"Permission request from be-dev (claude). Answer yes or no. The request, all of the last line, as the agent wrote it:\ntool \"{shownTool}\", input arguments=\"echo\\u001b[31m hi\\u0000\", in \"{shownCwd}\"", q.Body);
        Assert.DoesNotContain(q.Body.Split('\n', 2)[1], char.IsControl);
        await f.AnswerAsync("human", q, "no");
        await CompleteAsync(f, decision);
    }

    [Fact]
    public async Task A_tool_name_longer_than_100_characters_is_denied_without_asking()
    {
        // HOTFIX-005 (4): nothing approvable is ever cut.
        await using var f = await StartAsync();

        var verdict = await f.Decision(Agent()).DecideAsync(Request(new string('T', 300), "x", "/w"), CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(verdict.Allowed);
        Assert.Equal("request too long to show; ask human in a message", verdict.Message);
        Assert.Empty(await f.ThreadAsync());
    }

    [Fact]
    public async Task Every_input_field_is_shown_as_name_and_quoted_value()
    {
        // HOTFIX-005 (3): not only the command: a description or a flag can change what is approved.
        await using var f = await StartAsync();
        using var input = System.Text.Json.JsonDocument.Parse("""{"command":"ls -la","description":"list \"all\"","timeout":5,"run_in_background":true}""");

        var decision = f.Decision(Agent()).DecideAsync(PermitRequest.FromInput("Bash", input.RootElement, "/work/shop"), CancellationToken.None);
        var q = await f.QuestionAsync();

        Assert.Equal("Permission request from be-dev (claude). Answer yes or no. The request, all of the last line, as the agent wrote it:\ntool \"Bash\", input command=\"ls -la\", description=\"list \\\"all\\\"\", timeout=\"5\", run_in_background=\"true\", in \"/work/shop\"", q.Body);
        await f.AnswerAsync("human", q, "no");
        await CompleteAsync(f, decision);
    }

    [Fact]
    public async Task A_field_name_ending_in_a_line_break_is_quoted()
    {
        // T-22: .NET `$` also matches before a final \n, so the plain-name check anchors with \z.
        await using var f = await StartAsync();
        using var input = System.Text.Json.JsonDocument.Parse("""{"cmd\n":"ls"}""");

        var decision = f.Decision(Agent()).DecideAsync(PermitRequest.FromInput("Bash", input.RootElement, "/work/shop"), CancellationToken.None);
        var q = await f.QuestionAsync();

        Assert.Equal("Permission request from be-dev (claude). Answer yes or no. The request, all of the last line, as the agent wrote it:\ntool \"Bash\", input \"cmd\\n\"=\"ls\", in \"/work/shop\"", q.Body);
        await f.AnswerAsync("human", q, "no");
        await CompleteAsync(f, decision);
    }

    [Fact]
    public async Task A_long_text_field_is_shown_whole()
    {
        // PR #15 review 2: no summaries; what human reads is what they approve (the payload may come after any start).
        await using var f = await StartAsync();
        var content = new string('x', 150) + new string('y', 4850);
        var input = System.Text.Json.JsonSerializer.SerializeToElement(new { file_path = "/work/shop/a.txt", content, body = new string('b', 2500) });

        var decision = f.Decision(Agent()).DecideAsync(PermitRequest.FromInput("Write", input, "/work/shop"), CancellationToken.None);
        var q = await f.QuestionAsync();

        Assert.Contains($"content=\"{content}\"", q.Body, StringComparison.Ordinal);
        Assert.Contains($"body=\"{new string('b', 2500)}\"", q.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("sha256", q.Body, StringComparison.Ordinal);
        Assert.Contains("file_path=\"/work/shop/a.txt\"", q.Body, StringComparison.Ordinal);
        await f.AnswerAsync("human", q, "yes");
        Assert.True((await CompleteAsync(f, decision)).Allowed);
    }

    [Fact]
    public async Task A_field_too_long_to_show_is_denied_without_asking_and_logged()
    {
        await using var f = await StartAsync();
        var input = System.Text.Json.JsonSerializer.SerializeToElement(new { command = "echo " + new string('a', 8000) });

        var verdict = await f.Decision(Agent()).DecideAsync(PermitRequest.FromInput("Bash", input, "/w"), CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(verdict.Allowed);
        Assert.Equal("request too long to show; ask human in a message", verdict.Message);
        Assert.Empty(await f.ThreadAsync());
        var log = Assert.Single(f.Journal.Events, e => e.Event == "permission").Fields;
        Assert.Equal("deny", log["verdict"]);
        Assert.Equal("too_long", log["by"]);
    }

    [Fact]
    public async Task The_question_has_no_unicode_format_characters()
    {
        await using var f = await StartAsync();

        var decision = f.Decision(Agent()).DecideAsync(
            Request("Bash\u202Etxt.exe", "rm\u200B -rf\u2066 x\u2069", "/w\u202A\u202D\uFEFF"), CancellationToken.None);
        var q = await f.QuestionAsync();

        Assert.Equal("Permission request from be-dev (claude). Answer yes or no. The request, all of the last line, as the agent wrote it:\ntool \"Bash\\u202etxt.exe\", input arguments=\"rm\\u200b -rf\\u2066 x\\u2069\", in \"/w\\u202a\\u202d\\ufeff\"", q.Body);
        Assert.DoesNotContain(q.Body.Split('\n', 2)[1], c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format);
        await f.AnswerAsync("human", q, "no");
        await CompleteAsync(f, decision);
    }
}
