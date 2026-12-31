using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests.Runner;

public partial class RunnerLoopTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Manual_reset_starts_fresh_even_after_a_crash(bool turnInProgress, bool permissionLeft)
    {
        await using var f = await StartAsync();
        var old = Previous(f, turnInProgress: turnInProgress);
        f.Files.WriteState(old);
        if (permissionLeft)
        {
            var q = await f.QuestionAsync();
            f.Files.WritePermission(new PendingPermission(q.Id, "Bash", DateTimeOffset.UtcNow));
        }
        f.Agent = f.Agent with { NewSession = true };
        await f.SendAsync("continue");
        f.Start();
        await Eventually(() => f.Host.Turns.Count > 0, "turn");
        var turn = f.Host.Turns.First();
        await f.StopAsync();
        Assert.Equal("--session-id", Arg(turn, 1));
        Assert.Equal("manual", f.State.LastResetReason);
        Assert.NotEqual(old.SessionId, f.State.SessionId);
    }

    [Fact]
    public void A_limit_error_does_not_measure_zero()
    {
        var report = new ClaudeAdapter().Summarize([
            """{"type":"assistant","message":{"usage":{"input_tokens":11,"cache_read_input_tokens":90}}}""",
            """{"type":"assistant","message":{"model":"<synthetic>","usage":{"input_tokens":0,"output_tokens":0,"cache_creation_input_tokens":0,"cache_read_input_tokens":0}}}""",
            """{"type":"result","subtype":"success","is_error":true}"""], [], 1);
        Assert.Equal(101, report.ContextTokens);
    }

    [Fact]
    public async Task A_long_hold_counts_as_idle()
    {
        await using var f = await StartAsync();
        var ct = TestContext.Current.CancellationToken;
        await f.H.JoinAsync("fe-dev");
        using var sibling = f.Api("fe-dev");
        var id = Ulid.NewUlid().ToString();
        await sibling.StartAttemptAsync(f.ProjectId, "fe-dev", id, new AttemptStart("claude", "s", true), ct);
        await sibling.FinishAttemptAsync(f.ProjectId, "fe-dev", id,
            new AttemptFinish(DateTimeOffset.UtcNow, "failed", ClaudeLimit: true), ct);
        var end = DateTimeOffset.UtcNow.AddMinutes(-5);
        f.Files.WriteState(Previous(f, cli: "claude") with { LastTurn = new LastTurn { StartedAt = end, EndedAt = end } });
        f.Agent = f.Agent with { Cli = "claude", FreshAfterIdleMinutes = 60 };
        await f.SendAsync("during the hold");
        var clock = new RecordingClock(DateTimeOffset.UtcNow);
        // The hold polls after 30 seconds. Distinguish that timer from the ordinary runner poll.
        f.Timings = Fast with { Poll = TimeSpan.FromMinutes(1) };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(TimeSpan.FromSeconds(20));
        var run = f.Loop(clock).RunAsync(stop.Token);
        try
        {
            await clock.WaitForPollAsync(TimeSpan.FromSeconds(30), run);
            Assert.Equal(RunnerStatus.Paused, f.State.State);
            using var human = f.Api("human");
            await human.ClearClaudeLimitAsync(f.ProjectId, ct);
            clock.Advance(TimeSpan.FromHours(4));
            await Eventually(() => f.Host.Turns.Count > 0, "turn after the hold");
            Assert.Equal("--session-id", Arg(f.Host.Turns.First(), 1));
        }
        finally
        {
            await stop.CancelAsync();
            await run;
        }
    }
}
