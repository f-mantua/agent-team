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
}
