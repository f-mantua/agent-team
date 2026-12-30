using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;
using static AgentTeam.Cli.Tests.Runner.SessionOutput;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>
/// T-21 (R-03): a first turn interrupted after the CLI created the session must not leave sessionCreated=false, or every
/// next turn runs `--session-id` again and fails "Session ID … is already in use". Real <see cref="ClaudeAdapter"/>, fake process.
/// </summary>
public sealed class RunnerSessionCreatedTests() : RunnerScenario(new ClaudeAdapter(),
    new AgentSpec { Name = "be-dev", Role = "dev", Cli = "claude", Workdir = "/work/shop" })
{
    [Fact]
    public async Task A_first_turn_stopped_after_the_cli_reported_our_session_marks_it_created()
    {
        Host.Turn = async (invocation, stdout, _, ct) =>
        {
            stdout(ClaudeInit(SessionOf(invocation)));
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        };
        Start();
        await WaitingAsync();

        await SendAsync("please build");
        await Eventually(() => Host.Turns.Count == 1, "turn running");
        await Task.Delay(100);
        files.RequestStop(new StopRequest(true, DateTimeOffset.UtcNow));
        await run!.WaitAsync(TimeSpan.FromSeconds(10));

        var state = files.ReadState()!;
        Assert.Equal(TurnOutcome.Interrupted, state.LastTurn!.Outcome);
        Assert.True(state.SessionCreated, "the CLI reported our session: it exists");
    }

    /// <summary>Whatever the outcome: a turn that fails on its own after the CLI reported our session still created it.</summary>
    [Fact]
    public async Task A_first_turn_that_fails_after_the_cli_reported_our_session_marks_it_created()
    {
        Host.Turn = (invocation, stdout, stderr, _) =>
        {
            stdout(ClaudeInit(SessionOf(invocation)));
            stderr("Error: something broke");
            return Task.FromResult(1);
        };
        Start(new RunnerTimings
        {
            TurnBackoff = [TimeSpan.FromSeconds(30)],
            Poll = TimeSpan.FromMilliseconds(10),
            WaitPerCall = TimeSpan.FromSeconds(1),
        });
        await WaitingAsync();

        await SendAsync("please build");
        await Eventually(() => files.ReadState() is { ConsecutiveFailures: 1, LastTurn.EndedAt: not null }, "failure counted");

        var state = files.ReadState()!;
        Assert.Equal(TurnOutcome.Failed, state.LastTurn!.Outcome);
        Assert.True(state.SessionCreated, "the CLI reported our session: it exists");
    }

    [Fact]
    public async Task A_first_turn_stopped_before_the_cli_reported_a_session_leaves_it_not_created()
    {
        Host.Turn = async (_, _, _, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        };
        Start();
        await WaitingAsync();

        await SendAsync("please build");
        await Eventually(() => Host.Turns.Count == 1, "turn running");
        await Task.Delay(100);
        files.RequestStop(new StopRequest(true, DateTimeOffset.UtcNow));
        await run!.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(files.ReadState()!.SessionCreated);
    }

    [Fact]
    public async Task A_first_turn_stopped_after_the_cli_reported_another_session_leaves_it_not_created()
    {
        Host.Turn = async (_, stdout, _, ct) =>
        {
            stdout(ClaudeInit(Guid.NewGuid().ToString()));
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        };
        Start();
        await WaitingAsync();

        await SendAsync("please build");
        await Eventually(() => Host.Turns.Count == 1, "turn running");
        await Task.Delay(100);
        files.RequestStop(new StopRequest(true, DateTimeOffset.UtcNow));
        await run!.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(files.ReadState()!.SessionCreated);
    }

    [Fact]
    public async Task Session_already_in_use_on_create_retries_once_with_resume()
    {
        Host.Turn = (invocation, stdout, stderr, _) =>
        {
            var id = SessionOf(invocation);
            if (invocation.Arguments.Contains("--session-id"))
            {
                stderr($"Error: Session ID {id} is already in use.");
                return Task.FromResult(1);
            }
            stdout(ClaudeInit(id));
            stdout(ClaudeResult(id));
            return Task.FromResult(0);
        };
        Start();
        await WaitingAsync();

        await SendAsync("please build");
        await Eventually(() => Host.Turns.Count >= 2 && files.ReadState() is { TurnInProgress: false, State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "retry done");

        var turns = Host.Turns.ToList();
        Assert.Equal(2, turns.Count);
        Assert.Contains("--session-id", turns[0].Arguments);
        Assert.Contains("--resume", turns[1].Arguments);
        var state = files.ReadState()!;
        Assert.True(state.SessionCreated);
        Assert.Equal(TurnOutcome.Ok, state.LastTurn!.Outcome);
        Assert.Equal(0, state.ConsecutiveFailures);
        Assert.Contains("session_in_use", File.ReadAllText(files.LogPath), StringComparison.Ordinal);
    }

    /// <summary>The reverse: marked created by a canceled turn, but the CLI had not saved it yet: create it again, once.</summary>
    [Fact]
    public async Task Session_not_found_on_resume_retries_once_creating_it_with_the_introduction()
    {
        var first = true;
        Host.Turn = async (invocation, stdout, stderr, ct) =>
        {
            var id = SessionOf(invocation);
            if (first)
            {
                first = false;
                stdout(ClaudeInit(id));
                await Task.Delay(Timeout.Infinite, ct);
            }
            if (invocation.Arguments.Contains("--resume"))
            {
                stderr($"No conversation found with session ID: {id}");
                return 1;
            }
            stdout(ClaudeInit(id));
            stdout(ClaudeResult(id));
            return 0;
        };
        Start();
        await WaitingAsync();
        await SendAsync("please build");
        await Eventually(() => Host.Turns.Count == 1, "first turn running");
        await Task.Delay(100);
        files.RequestStop(new StopRequest(true, DateTimeOffset.UtcNow));
        await run!.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(files.ReadState()!.SessionCreated);

        Start();
        await SendAsync("and test");
        await Eventually(() => Host.Turns.Count >= 3 && files.ReadState() is { TurnInProgress: false, State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "retry done");

        var turns = Host.Turns.ToList();
        Assert.Equal(3, turns.Count);
        Assert.Contains("--resume", turns[1].Arguments);
        Assert.Contains("--session-id", turns[2].Arguments);
        Assert.Equal(Prompts.First(Spec, []).Split('\n')[0], turns[2].Arguments[1].Split('\n')[0]);
        var state = files.ReadState()!;
        Assert.True(state.SessionCreated);
        Assert.Equal(TurnOutcome.Ok, state.LastTurn!.Outcome);
        Assert.Equal(0, state.ConsecutiveFailures);
        Assert.Contains("session_missing", File.ReadAllText(files.LogPath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_session_already_in_use_is_a_normal_failure()
    {
        Host.Turn = (invocation, _, stderr, _) =>
        {
            stderr($"Error: Session ID {Guid.NewGuid()} is already in use.");
            return Task.FromResult(1);
        };
        Start();
        await WaitingAsync();

        await SendAsync("please build");
        await Eventually(() => files.ReadState() is { ConsecutiveFailures: >= 1 }, "failure counted");

        Assert.All(Host.Turns, t => Assert.Contains("--session-id", t.Arguments));
        Assert.False(files.ReadState()!.SessionCreated);
    }

    /// <summary>pr-reviewer T-21: any failed turn that mentions our session id and "already in use" is not a session conflict.</summary>
    [Fact]
    public async Task A_failed_result_that_says_a_port_is_already_in_use_is_a_normal_failure_not_a_session_conflict()
    {
        Host.Turn = (invocation, stdout, _, _) =>
        {
            var id = SessionOf(invocation);
            stdout(ClaudeInit(id));
            stdout($$"""{"type":"result","subtype":"error_during_execution","is_error":true,"result":"listen EADDRINUSE: port already in use","session_id":"{{id}}"}""");
            return Task.FromResult(1);
        };
        Start();
        await WaitingAsync();

        await SendAsync("please build");
        await Eventually(() => files.ReadState() is { ConsecutiveFailures: >= 1 }, "failure counted");

        Assert.DoesNotContain("session_in_use", File.ReadAllText(files.LogPath), StringComparison.Ordinal);
        Assert.All(Host.Turns, t => Assert.Contains("--session-id", t.Arguments)); // never rerun as a resume at once
        Assert.Equal(1, files.ReadState()!.ConsecutiveFailures);
    }

    [Fact]
    public async Task A_result_that_says_no_conversation_found_for_another_text_is_a_normal_failure()
    {
        var first = true;
        Host.Turn = (invocation, stdout, _, _) =>
        {
            var id = SessionOf(invocation);
            if (first)
            {
                first = false;
                stdout(ClaudeInit(id));
                stdout(ClaudeResult(id));
                return Task.FromResult(0);
            }
            stdout($$"""{"type":"result","is_error":true,"result":"No conversation found in the search index","session_id":"{{id}}"}""");
            return Task.FromResult(1);
        };
        Start();
        await WaitingAsync();
        await SendAsync("first");
        await Eventually(() => files.ReadState() is { SessionCreated: true, LastTurn.EndedAt: not null, TurnInProgress: false }, "first done");

        await SendAsync("second");
        await Eventually(() => files.ReadState() is { ConsecutiveFailures: >= 1 }, "failure counted");

        Assert.DoesNotContain("session_missing", File.ReadAllText(files.LogPath), StringComparison.Ordinal);
    }

    /// <summary>pr-reviewer T-21: the retry is a turn like any other: maxTurnsPerHour (005 FR-011) holds it back.</summary>
    [Fact]
    public async Task The_session_retry_waits_for_the_turn_rate_limit()
    {
        Host.Turn = (invocation, stdout, stderr, _) =>
        {
            var id = SessionOf(invocation);
            if (invocation.Arguments.Contains("--session-id"))
            {
                stderr($"Error: Session ID {id} is already in use.");
                return Task.FromResult(1);
            }
            stdout(ClaudeInit(id));
            stdout(ClaudeResult(id));
            return Task.FromResult(0);
        };
        Start(new RunnerTimings
        {
            TurnBackoff = [TimeSpan.FromMilliseconds(50)],
            ServerBackoff = [TimeSpan.FromMilliseconds(50)],
            Poll = TimeSpan.FromMilliseconds(10),
            WaitPerCall = TimeSpan.FromSeconds(1),
            RateWindow = TimeSpan.FromSeconds(2),
        }, Spec with { MaxTurnsPerHour = 1 });
        await WaitingAsync();

        await SendAsync("please build");
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Paused, "paused by the rate limit");
        Assert.Single(Host.Turns); // the retry is held back by the window

        await Eventually(() => Host.Turns.Count == 2, "retry after the window");
        Assert.Contains("--resume", Host.Turns.ToList()[1].Arguments);
        // The introduction is kept: the session existed but may never have had the first prompt.
        Assert.Equal(Prompts.First(Spec, []).Split('\n')[0], Host.Turns.ToList()[1].Arguments[1].Split('\n')[0]);
    }

    /// <summary>tester + pr-reviewer T-21 round 2: a paused runner holds no session lock, so `team attach` can always enter.</summary>
    [Fact]
    public async Task While_the_retry_waits_for_the_rate_limit_the_session_lock_is_free()
    {
        Host.Turn = (invocation, _, stderr, _) =>
        {
            stderr($"Error: Session ID {SessionOf(invocation)} is already in use.");
            return Task.FromResult(1);
        };
        Start(LongBackoff(TimeSpan.FromMinutes(5)), Spec with { MaxTurnsPerHour = 1 });
        await WaitingAsync();
        await SendAsync("please build");
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Paused, "paused by the rate limit");

        using var attach = files.TryLockSession();

        Assert.NotNull(attach);
        Assert.Single(Host.Turns);
    }

    /// <summary>pr-reviewer T-21 round 2: after the wait the retry goes through the unacked check again.</summary>
    [Fact]
    public async Task A_message_acknowledged_while_the_retry_waits_is_not_delivered_again()
    {
        Host.Turn = (invocation, _, stderr, _) =>
        {
            stderr($"Error: Session ID {SessionOf(invocation)} is already in use.");
            return Task.FromResult(1);
        };
        var timings = LongBackoff(TimeSpan.FromMinutes(5)) with { RateWindow = TimeSpan.FromSeconds(2) };
        Start(timings, Spec with { MaxTurnsPerHour = 1 });
        await WaitingAsync();
        await SendAsync("please build");
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Paused, "paused by the rate limit");

        var ack = await h.RunAsync("--as", "be-dev", "ack", "--all"); // the agent handled it meanwhile (e.g. in an attach)
        Assert.True(ack.ExitCode == 0, ack.Error);

        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "back to waiting after the window");
        Assert.Single(Host.Turns);
        Assert.Contains("batch_already_handled", File.ReadAllText(files.LogPath), StringComparison.Ordinal);
    }

    /// <summary>tester + architect T-21 round 2: only the CLI's own stderr line counts, not a diagnostic quoted in a result.</summary>
    [Fact]
    public async Task A_diagnostic_quoted_in_a_failed_result_is_not_a_session_conflict_on_create()
    {
        Host.Turn = (invocation, stdout, _, _) =>
        {
            var id = SessionOf(invocation);
            stdout(ClaudeInit(id));
            stdout($$"""{"type":"result","is_error":true,"result":"the log says: Session ID {{id}} is already in use","session_id":"{{id}}"}""");
            return Task.FromResult(1);
        };
        Start(LongBackoff(TimeSpan.FromMinutes(5)));
        await WaitingAsync();

        await SendAsync("please build");
        await Eventually(() => files.ReadState() is { ConsecutiveFailures: 1, State: RunnerStatus.Waiting }, "normal failure and backoff");

        Assert.Single(Host.Turns);
        Assert.DoesNotContain("session_in_use", File.ReadAllText(files.LogPath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_diagnostic_quoted_in_a_failed_result_on_resume_keeps_the_session_created()
    {
        var first = true;
        Host.Turn = (invocation, stdout, _, _) =>
        {
            var id = SessionOf(invocation);
            stdout(ClaudeInit(id));
            if (first)
            {
                first = false;
                stdout(ClaudeResult(id));
                return Task.FromResult(0);
            }
            stdout($$"""{"type":"result","is_error":true,"result":"No conversation found with session ID: {{id}}","session_id":"{{id}}"}""");
            return Task.FromResult(1);
        };
        Start(LongBackoff(TimeSpan.FromMinutes(5)));
        await WaitingAsync();
        await SendAsync("first");
        await Eventually(() => files.ReadState() is { SessionCreated: true, LastTurn.EndedAt: not null, TurnInProgress: false }, "first done");

        await SendAsync("second");
        await Eventually(() => files.ReadState() is { ConsecutiveFailures: 1, State: RunnerStatus.Waiting }, "normal failure and backoff");

        Assert.True(files.ReadState()!.SessionCreated);
        Assert.Equal(2, Host.Turns.Count);
        Assert.DoesNotContain("session_missing", File.ReadAllText(files.LogPath), StringComparison.Ordinal);
    }

    /// <summary>pr-reviewer T-21 round 3: a deferred (not yet fitted) message survives the retry even when its inbox read fails.</summary>
    [Fact]
    public async Task A_deferred_message_survives_the_session_retry_when_the_retry_inbox_read_fails()
    {
        var starts = 0;
        Host.Turn = (invocation, stdout, stderr, _) =>
        {
            var id = SessionOf(invocation);
            if (Interlocked.Increment(ref starts) == 1)
            {
                failNextInbox = true; // the read the retry makes under the lock
                stderr($"Error: Session ID {id} is already in use.");
                return Task.FromResult(1);
            }
            stdout(ClaudeInit(id));
            stdout(ClaudeResult(id));
            return Task.FromResult(0);
        };
        Start(LongBackoff(TimeSpan.FromMilliseconds(50)));
        await WaitingAsync();

        var big = new string('x', 50 * 1024);
        await SendAsync("one " + big);
        await SendAsync("two " + big);
        await Eventually(() => Host.Turns.Count >= 3 && files.ReadState() is { State: RunnerStatus.Waiting, TurnInProgress: false }, "all delivered");

        Assert.Equal(3, Host.Turns.Count); // conflict, the first message resumed, then the deferred one
        Assert.Empty(files.ReadState()!.PendingMessages);
    }

    private static RunnerTimings LongBackoff(TimeSpan backoff) => new()
    {
        TurnBackoff = [backoff],
        ServerBackoff = [TimeSpan.FromMilliseconds(50)],
        Poll = TimeSpan.FromMilliseconds(10),
        WaitPerCall = TimeSpan.FromSeconds(1),
    };

    [Fact]
    public async Task A_stop_request_while_the_retry_waits_for_the_rate_limit_ends_the_runner_without_a_second_start()
    {
        Host.Turn = (invocation, _, stderr, _) =>
        {
            stderr($"Error: Session ID {SessionOf(invocation)} is already in use.");
            return Task.FromResult(1);
        };
        Start(new RunnerTimings
        {
            TurnBackoff = [TimeSpan.FromMilliseconds(50)],
            ServerBackoff = [TimeSpan.FromMilliseconds(50)],
            Poll = TimeSpan.FromMilliseconds(10),
            WaitPerCall = TimeSpan.FromSeconds(1),
            RateWindow = TimeSpan.FromMinutes(5),
        }, Spec with { MaxTurnsPerHour = 1 });
        await WaitingAsync();
        await SendAsync("please build");
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Paused, "paused by the rate limit");

        files.RequestStop(new StopRequest(true, DateTimeOffset.UtcNow));
        await run!.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Single(Host.Turns);
    }

    // ---- helpers -----------------------------------------------------------------------------------------------

    /// <summary>Fails the next read of the unacknowledged inbox once when <see cref="FailNextInbox"/> is set (a transient server hiccup).</summary>
    private volatile bool failNextInbox;

    protected override HttpMessageHandler Through(HttpMessageHandler server) => new InboxFlake(this, server);

    private sealed class InboxFlake(RunnerSessionCreatedTests test, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (test.failNextInbox && request.Method == HttpMethod.Get
                && request.RequestUri!.AbsolutePath.EndsWith("/inbox", StringComparison.Ordinal))
            {
                test.failNextInbox = false;
                throw new HttpRequestException("transient failure");
            }
            return base.SendAsync(request, ct);
        }
    }
}
