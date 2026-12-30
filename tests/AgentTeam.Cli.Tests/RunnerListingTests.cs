using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Runner;
using AgentTeam.Cli.Runner.Permit;
using AgentTeam.Contracts;
using AgentTeam.FakeCli;

namespace AgentTeam.Cli.Tests;

public sealed partial class RunnerCommandsTests
{
    [Fact]
    public async Task Runners_lists_every_agent_with_derived_states()
    {
        Agents("""
            {"version":1,"agents":[
              {"name":"be-dev","role":"dev","cli":"claude"},
              {"name":"fe-dev","role":"dev","cli":"copilot"},
              {"name":"qa","role":"tester","cli":"claude"},
              {"name":"ops","role":"ops","cli":"claude"},
              {"name":"docs","role":"writer","cli":"claude"}]}
            """);
        var now = DateTimeOffset.UtcNow;
        RunnerState State(string agent, RunnerStatus status, string? error = null) => new()
        {
            Agent = agent, ProjectId = projectId, Cli = agent == "fe-dev" ? "copilot" : "claude", CliVersion = "2.1.341", Pid = 1,
            State = status, Since = now, SessionId = "5f0c2f4e-0000-4000-8000-00000000000" + agent.Length, SessionCreated = true,
            TurnStarts = [now.AddMinutes(-90), now.AddMinutes(-30), now.AddMinutes(-5)],
            LastTurn = new LastTurn { StartedAt = now.AddMinutes(-5), EndedAt = now.AddMinutes(-4), ExitCode = 0, Outcome = TurnOutcome.Ok, CostUsd = 0.184m },
            LastError = error,
        };
        var be = Files("be-dev");
        be.WriteState(State("be-dev", RunnerStatus.Running));
        be.WritePermission(new PendingPermission("01QUESTION", "Bash", now));
        var fe = Files("fe-dev");
        fe.WriteState(State("fe-dev", RunnerStatus.Waiting) with { PendingMessages = ["a", "b"] });
        var qa = Files("qa");
        qa.WriteState(State("qa", RunnerStatus.Waiting));
        var ops = Files("ops");
        ops.WriteState(State("ops", RunnerStatus.Failed, "exit 1 without a result"));
        await using var beLive = new SimulatedRunner(be);
        await using var feLive = new SimulatedRunner(fe);
        using var attached = fe.TryLockSession()!;

        var res = await Run("runners");
        var json = await Run("--json", "runners");
        Assert.Contains("usageAsOf", json.Out);

        Assert.True(res.ExitCode == 0, res.Error);
        AssertRunnerRows(Lines(res.Out));
        var terminal = await Cli.RunAsync(Env() with { OutputIsTerminal = true }, ["runners"]);
        Assert.Contains("\u001b[33mattached (2 held)\u001b[0m", terminal.Out);

        Assert.True(json.ExitCode == 0, json.Error);
        var array = JsonNode.Parse(json.Out)!.AsArray();
        Assert.Equal(["be-dev", "fe-dev", "qa", "ops", "docs"], array.Select(a => (string)a!["agent"]!));
        Assert.Equal(["permission", "attached", "stopped", "failed", "stopped"], array.Select(a => (string)a!["state"]!));
        Assert.Equal("5f0c2f4e-0000-4000-8000-000000000006", (string?)array[0]!["sessionId"]);
        Assert.Equal(0.184m, (decimal)array[0]!["lastTurn"]!["costUsd"]!);
    }

    static void AssertRunnerRows(IReadOnlyList<string> lines)
    {
        Assert.Equal(13, lines.Count);
        Assert.StartsWith("Usage today (UTC)", lines[6], StringComparison.Ordinal);
        Assert.StartsWith("  Project:", lines[7], StringComparison.Ordinal);
        Assert.StartsWith("AGENT", lines[0], StringComparison.Ordinal);
        string Row(string agent) => lines.Single(l => l.StartsWith(agent + " ", StringComparison.Ordinal));
        Assert.Contains("permission", Row("be-dev"), StringComparison.Ordinal);
        Assert.Contains("01QUESTION", Row("be-dev"), StringComparison.Ordinal);
        Assert.Contains("5f0c2f4e", Row("be-dev"), StringComparison.Ordinal);
        Assert.DoesNotContain("5f0c2f4e-0000", Row("be-dev"), StringComparison.Ordinal);
        Assert.Contains(" 2 ", Row("be-dev"), StringComparison.Ordinal);
        // The CLI's cost is an estimate at API prices, not a charge (subscription logins pay nothing extra).
        Assert.Contains("ok, est. API cost $0.18", Row("be-dev"), StringComparison.Ordinal);
        Assert.Contains("attached (2 held)", Row("fe-dev"), StringComparison.Ordinal);
        Assert.Contains("stopped (runner gone)", Row("qa"), StringComparison.Ordinal);
        Assert.DoesNotContain("runner gone", Row("docs"), StringComparison.Ordinal);
        Assert.Contains("failed", Row("ops"), StringComparison.Ordinal);
        Assert.Contains("exit 1 without a result", Row("ops"), StringComparison.Ordinal);
        Assert.Contains("stopped", Row("docs"), StringComparison.Ordinal);
    }
}
