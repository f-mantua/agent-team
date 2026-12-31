using AgentTeam.Contracts;
using System.Text.Json.Nodes;
using AgentTeam.Cli.Runner;

namespace AgentTeam.Cli.Tests.Runner;

public partial class RunnerLoopTests
{
    [Fact]
    public void Claude_context_uses_last_assistant_input_including_cache()
    {
        var report = new ClaudeAdapter().Summarize([
            """{"type":"assistant","message":{"usage":{"input_tokens":800}}}""",
            """{"type":"assistant","message":{"usage":{"input_tokens":17,"cache_read_input_tokens":80,"cache_creation_input_tokens":4,"output_tokens":500}}}""",
            """{"type":"result","subtype":"success","usage":{"input_tokens":999}}"""
        ], [], 0);
        Assert.Equal(101, report.ContextTokens);
    }

    [Theory]
    [InlineData(120, false, null)]
    [InlineData(59, false)]
    [InlineData(60, false)]
    [InlineData(61, true)]
    [InlineData(120, false, 60, 60)]
    [InlineData(120, true, 60, 61)]
    [InlineData(5, false, 60, 90)]
    public async Task Idle_threshold_is_strict_and_keeps_the_triggering_message(
        int minutes, bool fresh, int? threshold = 60, int? minutesSinceDetach = null)
    {
        await using var f = await StartAsync();
        var config = JsonNode.Parse("""{"version":1,"agents":[{"name":"be-dev","role":"dev","cli":"claude","freshAfterIdleMinutes":60}]}""")!;
        if (threshold == null) config["agents"]![0]!.AsObject().Remove("freshAfterIdleMinutes");
        f.Agent = AgentsFile.Parse(config, "/work/shop", "test").Single() with { Cli = "fake" };
        var clock = new RecordingClock(DateTimeOffset.UtcNow);
        var end = clock.GetUtcNow().AddMinutes(-minutes);
        f.Files.WriteState(Previous(f) with { LastTurn = new LastTurn { StartedAt = end.AddSeconds(-5), EndedAt = end } });
        if (minutesSinceDetach is int ago) f.Files.RecordDetach(clock.GetUtcNow().AddMinutes(-ago));
        f.Host.Turn = (_, _) =>
        {
            f.Files.RequestStop(new StopRequest(false, clock.GetUtcNow()));
            return Task.FromResult(0);
        };
        if (fresh) await SeedTaskAsync(f);
        await f.SendAsync("keep this message");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(15));
        Assert.Equal(RunnerExit.Stopped, await f.Loop(clock).RunAsync(stop.Token));
        var turn = Assert.Single(f.Host.Turns);
        Assert.Equal(fresh ? "--session-id" : "--resume", Arg(turn, 1));
        Assert.Contains("keep this message", Arg(turn, 4));
        if (fresh)
        {
            Assert.Contains("Session brief", Arg(turn, 4));
            Assert.Contains("Active task", Arg(turn, 4));
            Assert.Contains("branch-for-review", Arg(turn, 4));
            Assert.Contains("Last handoff", Arg(turn, 4));
            Assert.Equal(1, f.State.ResetsOn(clock.GetUtcNow()));
            Assert.Equal(0, f.State.ResetsOn(clock.GetUtcNow().AddDays(1)));
            Assert.Contains(f.Log(), row => (string?)row["event"] == "session_reset" && (string?)row["reason"] == "idle");
        }
    }

    static async Task SeedTaskAsync(Fixture f)
    {
        using var owner = f.Api("human");
        using var runner = f.Api("be-dev");
        var ct = TestContext.Current.CancellationToken;
        var task = await owner.CreateTaskAsync(f.ProjectId, new()
        {
            Title = "Active task", Refs = [new() { Kind = RefKind.Branch, Value = "branch-for-review" }],
        }, ct);
        await runner.ClaimTaskAsync(f.ProjectId, task.Number, ct);
        await runner.SendAsync(f.ProjectId, new()
        {
            Type = MessageType.Handoff, Thread = task.Number, To = ["human"], Body = "Last handoff",
        }, ct);
    }

    [Fact]
    public async Task Enabling_and_disabling_idle_rotation_require_review()
    {
        await using var f = await StartAsync();
        var enabled = f.Agent with { FreshAfterIdleMinutes = 60 };
        Assert.Contains(WiderPermissions.FirstStart("/work/shop", enabled), c => c.Contains("idle"));
        Assert.Contains(WiderPermissions.Changes(GrantedPermissions.From(f.Agent), enabled), c => c.Contains("idle"));
        Assert.Contains(WiderPermissions.Changes(GrantedPermissions.From(enabled), f.Agent), c => c.Contains("idle"));
        Assert.Empty(WiderPermissions.Changes(GrantedPermissions.From(enabled), enabled));
    }

    [Fact]
    public async Task Pending_permission_prevents_idle_rotation()
    {
        await using var f = await StartAsync();
        f.Agent = f.Agent with { FreshAfterIdleMinutes = 60 };
        var end = DateTimeOffset.UtcNow.AddHours(-2);
        f.Files.WriteState(Previous(f) with { LastTurn = new LastTurn { StartedAt = end, EndedAt = end } });
        f.Start();
        await Eventually(() => f.Events().Contains("waiting"), "runner waiting");
        var q = await f.QuestionAsync();
        f.Files.WritePermission(new PendingPermission(q.Id, "Bash", DateTimeOffset.UtcNow));
        await f.SendAsync("continue");
        await Eventually(() => f.Host.Turns.Count > 0, "turn starts");
        Assert.Equal("--resume", Arg(Assert.Single(f.Host.Turns), 1));
        await f.StopAsync();
    }

    [Fact]
    public async Task Claude_context_above_the_limit_retires_the_session()
    {
        await using var f = await StartAsync();
        var report = new ClaudeAdapter().Summarize([
            """{"type":"assistant","message":{"usage":{"input_tokens":11,"cache_read_input_tokens":90}}}""",
            """{"type":"result","subtype":"success"}"""
        ], [], 0);
        f.Files.WriteState(Previous(f) with { ContextTokens = report.ContextTokens });
        f.Agent = f.Agent with { RotateAbove = 100 };
        f.Start();
        await Eventually(() => f.Events().Contains("waiting"), "rotation complete");
        Assert.Equal("context", f.State.LastResetReason);
        Assert.False(f.State.SessionCreated);
        await f.StopAsync();
    }

    [Fact]
    public async Task A_message_waiting_for_attach_resumes_the_session_after_detach()
    {
        await using var f = await StartAsync();
        f.Agent = f.Agent with { FreshAfterIdleMinutes = 60 };
        var end = DateTimeOffset.UtcNow.AddHours(-2);
        var previous = Previous(f) with { LastTurn = new LastTurn { StartedAt = end, EndedAt = end } };
        f.Files.WriteState(previous);
        using var attach = f.Files.TryLockSession()!;
        await f.SendAsync("new work");
        f.Start();
        await Eventually(() => f.Events().Contains("attach_wait"), "waiting for attach");
        Assert.Equal(previous.SessionId, f.State.SessionId);
        Assert.Empty(f.Host.Turns);
        f.Files.RecordDetach(DateTimeOffset.UtcNow);
        attach.Dispose();
        await Eventually(() => f.Host.Turns.Count > 0, "resumed turn");
        Assert.Equal(previous.SessionId, f.State.SessionId);
        Assert.Equal("--resume", Arg(Assert.Single(f.Host.Turns), 1));
        await f.StopAsync();
    }
}
