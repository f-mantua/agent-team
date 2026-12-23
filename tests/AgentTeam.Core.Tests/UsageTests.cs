using AgentTeam.Contracts;

namespace AgentTeam.Core.Tests;

public class UsageTests
{
    [Fact]
    public async Task Regressions_and_unpriced_turns_leave_known_cost_partial()
    {
        var t = await Team1.CreateAsync(("dev","dev","default"), ("qa","tester","default"));
        async Task Record(string agent, decimal? cost, bool fresh)
        {
            var id = t.Core.Ids.NewId();
            var ct = TestContext.Current.CancellationToken;
            await t.Core.Usage.StartAsync(t[agent], agent, id, new(cost == null ? "codex" : "claude", "s", fresh), ct);
            await t.Core.Usage.FinishAsync(t[agent], agent, id,
                new(t.H.Time.GetUtcNow(), "completed", "s", new(1,2,3,4,10), CumulativeUsd: cost), ct);
        }
        await Record("dev", 2, true);
        await Record("dev", 1, false);
        await Record("dev", 5, false);
        await Record("qa", null, true);
        var project = (await t.Core.Usage.GetAsync(t["human"], TestContext.Current.CancellationToken)).Project!;
        Assert.Equal(5m, project.EstimatedUsd);
        Assert.Equal("partial", project.Coverage["estimatedUsd"]);
        Assert.Equal(40, project.Tokens.Total);
        Assert.Null(project.ContextTokens);
    }

    [Fact]
    public async Task Lost_admission_response_is_rechecked_after_sibling_limit()
    {
        var t = await Team1.CreateAsync(("a","dev","default"), ("b","dev","default"), ("c","dev","default"));
        var ct = TestContext.Current.CancellationToken;
        var now = t.H.Time.GetUtcNow();
        var id = t.Core.Ids.NewId();
        var other = t.Core.Ids.NewId();
        Task<Admission> Start(string agent, string attempt, string cli = "claude") =>
            t.Core.Usage.StartAsync(t[agent], agent, attempt, new(cli, "s", true), ct);
        Assert.True((await Start("a", id)).Admitted);
        await Start("b", other);
        var limit = new AttemptFinish(now, "failed", ClaudeLimit:true, ResetAt:now.AddHours(1));
        await t.Core.Usage.FinishAsync(t["b"], "b", other, limit, ct);
        await t.Core.Usage.FinishAsync(t["b"], "b", other, limit, ct);
        Assert.False((await Start("a", id)).Admitted);
        Assert.True((await Start("c", t.Core.Ids.NewId(), "codex")).Admitted);
        Assert.Single(await t.Core.Messaging.InboxAsync(t["human"]));
        t.H.Time.Advance(TimeSpan.FromHours(1));
        Assert.True((await Start("a", t.Core.Ids.NewId())).Admitted);
        Assert.Equal(0, (await t.Core.Usage.GetAsync(t["a"], ct)).Agents["a"].TurnsToday);
    }
}
