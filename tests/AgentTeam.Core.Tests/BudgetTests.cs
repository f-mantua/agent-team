using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests;

public class BudgetTests
{
    [Fact]
    public async Task Hourly_overshoot_and_daily_cost_expire_independently()
    {
        var t = await Team1.CreateAsync(("dev","dev","default"));
        var ct = TestContext.Current.CancellationToken;
        var service = t.Core.Usage;
        var policy = await service.SetPolicyAsync(t["human"], "dev", new(0, new(TokensPerHour:100, UsdPerDay:5)), ct);
        Task<Admission> Start(string id) => service.StartAsync(t["dev"], "dev", id, new("claude","s",true,policy.Revision), ct);
        foreach (var n in new long[] {90,15})
        {
            var id = t.Core.Ids.NewId();
            Assert.True((await Start(id)).Admitted);
            await service.FinishAsync(t["dev"], "dev", id, new(t.H.Time.GetUtcNow(), "completed", "s",
                new(n,0,0,0,n), CumulativeUsd:n == 90 ? 2 : 5), ct);
        }
        Assert.Equal(2, (await Start(t.Core.Ids.NewId())).Holds.Count);
        Assert.False((await Start(t.Core.Ids.NewId())).Admitted);
        Assert.Single(await t.Core.Messaging.InboxAsync(t["human"]));
        t.H.Time.Advance(TimeSpan.FromHours(1));
        Assert.Single((await Start(t.Core.Ids.NewId())).Holds);
        t.H.Time.Advance(TimeSpan.FromHours(13));
        Assert.True((await Start(t.Core.Ids.NewId())).Admitted);
    }

    [Fact]
    public async Task Missing_tokens_hold_until_expiry_and_unsupported_metrics_fail()
    {
        var t = await Team1.CreateAsync(("dev","dev","default"));
        var ct = TestContext.Current.CancellationToken;
        var service = t.Core.Usage;
        var id = t.Core.Ids.NewId();
        await Assert.ThrowsAsync<TeamException>(() => service.SetPolicyAsync(t["human"], "dev", new(0,new(-1)),ct));
        await service.SetPolicyAsync(t["human"], "dev", new(0,new(1)),ct);
        await Assert.ThrowsAsync<TeamException>(() => service.StartAsync(t["dev"],"dev",id,new("copilot","s",true,1),ct));
        await service.StartAsync(t["dev"], "dev", id, new("codex","s",true,1),ct);
        var summary = await service.FinishAsync(t["dev"], "dev",id,new(t.H.Time.GetUtcNow(),"incomplete"),ct);
        Assert.Contains("unknown", Assert.Single(summary.Holds).Reason);
    }
}
