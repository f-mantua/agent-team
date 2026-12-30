using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using AgentTeam.Cli.Client;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests.Runner;

public partial class RunnerLoopTests
{
    static Task<MessageDto> Directive(TeamApiClient human, Fixture f, string body) =>
        human.SendAsync(f.ProjectId, new SendMessageRequest
        {
            To = ["be-dev"], Type = MessageType.Directive, Body = body,
        }, TestContext.Current.CancellationToken);

    static async Task<List<MessageDto>> Notices(TeamApiClient human, Fixture f) =>
        [.. (await human.InboxAsync(f.ProjectId, false, 50, TestContext.Current.CancellationToken))
            .Where(m => m.Thread == "runner-be-dev" && m.Body.Contains("is attached", StringComparison.Ordinal))];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rate_limit_still_reports_an_attach_and_directives(bool attachBeforePause)
    {
        await using var f = await StartAsync();
        f.Agent = f.Agent with { MaxTurnsPerHour = 1 };
        f.Timings = Fast with
        {
            RateWindow = TimeSpan.FromHours(1),
            AttachRefresh = TimeSpan.FromMilliseconds(50),
            AttachNotice = TimeSpan.FromMilliseconds(150),
        };
        f.Files.WriteState(Previous(f) with { TurnStarts = [DateTimeOffset.UtcNow], TurnInProgress = false, PendingMessages = [] });
        using var early = attachBeforePause ? f.Files.TryLockSession() : null;
        using var human = f.Api("human");
        f.Start();
        await f.SendAsync("ordinary work");
        await Eventually(() => f.State.State == RunnerStatus.Paused, "rate limited");
        using var late = attachBeforePause ? null : f.Files.TryLockSession();
        Assert.NotNull(early ?? late);
        await EventuallyAsync(async () => (await Notices(human, f)).Count == 1, "ordinary attach notice");
        await Directive(human, f, "act now");
        await EventuallyAsync(async () => (await Notices(human, f)).Count == 2, "directive notice");
        Assert.Single(await Notices(human, f), m => m.Body.Contains("directive", StringComparison.Ordinal));
        (early ?? late)!.Dispose();
        Assert.Equal(RunnerStatus.Paused, f.State.State);
        Assert.Empty(f.Host.Turns);
    }

    sealed class TimeoutFirstNotice(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public int Attempts;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith("/messages", StringComparison.Ordinal)
                && Interlocked.Increment(ref Attempts) == 1)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            return await base.SendAsync(request, ct);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rotation_tracks_work_retries_a_timed_out_notice_and_resumes_after_detach(bool manual)
    {
        await using var f = await StartAsync();
        f.Agent = f.Agent with { NewSession = manual, RotateAbove = 100 };
        f.Files.WriteState(Previous(f) with { ContextTokens = 101 });
        f.Timings = Fast with { AttachRefresh = TimeSpan.FromMilliseconds(50) };
        using var attach = f.Files.TryLockSession()!;
        using var gate = new TimeoutFirstNotice(f.H.Handler);
        var token = new CredentialStore(f.H.Dirs.DataDir).Get(f.ProjectId, "be-dev");
        f.Connect = _ => Task.FromResult(TeamApiClient.Create(f.H.Environment() with { HttpHandler = gate }, Server, token));
        var question = await f.QuestionAsync();
        await f.AnswerAsync(question.Id, "yes");
        using var human = f.Api("human");
        var directive = await Directive(human, f, "resume this");
        f.Start();
        await EventuallyAsync(async () => (await Notices(human, f))
            .Any(m => m.Thread == "runner-be-dev" && m.Body.Contains("1 message waiting", StringComparison.Ordinal)), "retried notice");
        Assert.Equal(2, gate.Attempts);
        Assert.Equal([directive.Id], f.State.PendingMessages);
        Assert.Empty(f.Host.Turns);
        attach.Dispose();
        await Eventually(() => !f.Host.Turns.IsEmpty && f.State.PendingMessages.Count == 0, "work after rotation");
        Assert.Contains("resume this", Arg(Assert.Single(f.Host.Turns), 4));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rotation_without_attach_starts_no_turn_for_an_old_unacked_message(bool manual)
    {
        await using var f = await StartAsync();
        await f.SendAsync("old, handled by a turn, never acked");
        await DeliverAsync(f); // delivered in an earlier runner's life, no longer pending
        f.Agent = f.Agent with { NewSession = manual, RotateAbove = 100 };
        f.Files.WriteState(Previous(f) with { ContextTokens = 101 });
        f.Start();
        await Eventually(() => f.Events().Contains("session_reset"), "rotated");
        await Eventually(() => f.Events().Contains("waiting"), "waiting after rotation");
        Assert.Empty(f.Host.Turns);
        Assert.Empty(f.State.PendingMessages);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rotation_recovers_a_message_read_by_attach_after_the_last_poll(bool manual)
    {
        await using var f = await StartAsync(1000);
        f.Agent = f.Agent with { NewSession = manual, RotateAbove = 100 };
        f.Files.WriteState(Previous(f) with { ContextTokens = 101, TurnInProgress = false, PendingMessages = [] });
        f.Timings = Fast with { AttachRefresh = TimeSpan.FromMinutes(5) }; // the detach comes before the next refresh
        using var attach = f.Files.TryLockSession()!;
        f.Start();
        await Eventually(() => f.Events().Contains("attach_wait"), "attached");
        await f.SendAsync("late-work");
        {
            using var agent = f.Api("be-dev"); // the attached session looks at its inbox and does not acknowledge
            Assert.Single(await agent.InboxAsync(f.ProjectId, true, 100, TestContext.Current.CancellationToken));
        }
        attach.Dispose();

        await Eventually(() => f.Host.Turns.Any(t => Arg(t, 4).Contains("late-work", StringComparison.Ordinal)), "a turn with the late message");
    }

    [Fact]
    public async Task A_batch_acknowledged_while_attach_held_the_session_runs_no_turn()
    {
        // PR #14 second review (item 8): the human handled it in the attached session.
        await using var f = await StartAsync();
        f.Files.EnsureDirectory();
        var attach = f.Files.TryLockSession()!;
        f.Start();
        await f.SendAsync("handled while attached");
        await Eventually(() => f.Events().Contains("attach_wait"), "attach_wait");
        using (var agent = f.Api("be-dev"))
        {
            var inbox = await agent.InboxAsync(f.ProjectId, true, 50, CancellationToken.None);
            await agent.AckAsync(f.ProjectId, [.. inbox.Select(m => m.Id)], CancellationToken.None);
        }

        attach.Dispose();
        await Eventually(() => f.Events().Contains("batch_already_handled"), "batch_already_handled");
        await Eventually(() => f.State.State == RunnerStatus.Waiting, "waiting");

        Assert.Empty(f.Host.Turns);
        Assert.Empty(f.State.PendingMessages);
    }

    [Fact]
    public async Task Only_the_messages_still_unacknowledged_after_attach_reach_the_turn()
    {
        await using var f = await StartAsync();
        f.Files.EnsureDirectory();
        var attach = f.Files.TryLockSession()!;
        f.Start();
        await f.SendAsync("first-handled");
        await Eventually(() => f.Events().Contains("attach_wait"), "attach_wait");
        await f.SendAsync("second-open");
        using (var agent = f.Api("be-dev"))
        {
            var inbox = await agent.InboxAsync(f.ProjectId, true, 50, CancellationToken.None);
            await agent.AckAsync(f.ProjectId, [inbox.Single(m => m.Body == "first-handled").Id], CancellationToken.None);
        }

        attach.Dispose();
        await Eventually(() => f.Host.Turns.Count == 1, "turn");

        // second-open was read (so delivered) by the attached session's inbox: wait will not return it, the turn must.
        Assert.DoesNotContain("first-handled", Arg(f.Host.Turns.Single(), 4), StringComparison.Ordinal);
        Assert.Contains("second-open", Arg(f.Host.Turns.Single(), 4), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Attach_reports_held_work_once_and_a_later_directive_once(bool ordinaryNoticeFirst)
    {
        await using var f = await StartAsync();
        f.Timings = Fast with
        {
            AttachRefresh = TimeSpan.FromMilliseconds(50),
            AttachNotice = ordinaryNoticeFirst ? TimeSpan.FromMilliseconds(150) : TimeSpan.FromMinutes(5),
        };
        f.Files.EnsureDirectory();
        using var attach = f.Files.TryLockSession()!;
        using var human = f.Api("human");
        var ct = TestContext.Current.CancellationToken;
        f.Start();
        await f.SendAsync("initial work");
        await Eventually(() => f.Events().Contains("attach_wait"), "attached");
        if (ordinaryNoticeFirst)
        {
            await EventuallyAsync(async () => (await Notices(human, f)).Count == 1, "ordinary notice");
            Assert.Contains("1 message", (await Notices(human, f)).Single().Body);
        }
        await Directive(human, f, "private directive one");
        var expected = ordinaryNoticeFirst ? 2 : 1;
        await EventuallyAsync(async () => (await Notices(human, f)).Count == expected, "directive notice");
        var notice = (await Notices(human, f)).Last();
        Assert.Equal(MessageType.Info, notice.Type);
        Assert.Contains("2 messages", notice.Body);
        Assert.Contains("directive", notice.Body);
        Assert.Contains("be-dev", notice.Body);
        Assert.DoesNotContain("private", notice.Body);
        var handled = await Directive(human, f, "handled manually");
        await Eventually(() => f.State.PendingMessages.Count == 3, "new message persisted");
        using var agent = f.Api("be-dev");
        await agent.AckAsync(f.ProjectId, [handled.Id], ct);
        await Eventually(() => f.State.PendingMessages.Count == 2, "ack removed");
        Assert.Equal(expected, (await Notices(human, f)).Count);
        Assert.Empty(f.Host.Turns);
        attach.Dispose();
        await Eventually(() => !f.Host.Turns.IsEmpty, "resumed");
        var prompt = Arg(f.Host.Turns.First(), 4);
        Assert.Contains("initial work", prompt);
        Assert.Contains("private directive one", prompt);
        Assert.DoesNotContain("handled manually", prompt);
    }

    [Fact]
    public async Task No_turn_starts_while_someone_holds_the_session_lock()
    {
        await using var f = await StartAsync();
        f.Files.EnsureDirectory();
        var attach = f.Files.TryLockSession()!;
        f.Start();

        await f.SendAsync("work");
        await Eventually(() => f.Events().Contains("attach_wait"), "attach_wait");
        await Task.Delay(200);
        Assert.Empty(f.Host.Turns);

        attach.Dispose();
        await Eventually(() => f.Host.Turns.Count == 1, "turn after release");
    }
}
