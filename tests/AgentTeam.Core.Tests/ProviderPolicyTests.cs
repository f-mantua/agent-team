using AgentTeam.Contracts;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Services;
using static AgentTeam.Core.Tests.Services.PermissionScenario;

namespace AgentTeam.Core.Tests;

public sealed class ProviderPolicyTests
{
    [Theory]
    [InlineData("claude", true, true)]
    [InlineData("codex", true, false)]
    [InlineData("copilot", false, false)]
    [InlineData("Claude", false, false)]
    [InlineData("custom", false, false)]
    [InlineData(null, true, true)]
    public void Limits_require_metrics_the_provider_reports(string? id, bool tokens, bool usd)
    {
        void Check(UsageLimits limits, bool accepted)
        {
            if (accepted) UsageService.ValidateLimits(limits, id);
            else Assert.Equal(ErrorCodes.ValidationError, Assert.Throws<TeamException>(() => UsageService.ValidateLimits(limits, id)).Code);
        }
        Check(new(TokensPerHour: 10), tokens);
        Check(new(UsdPerDay: 1), usd);
        Check(new(UsdPerHour: 1), usd);
        UsageService.ValidateLimits(null, id);
    }

    [Theory]
    [InlineData(CliKind.Claude, true)]
    [InlineData(CliKind.Copilot, false)]
    [InlineData(CliKind.Codex, false)]
    public async Task Shared_hold_affects_the_same_leads_in_usage_and_permission_routing(CliKind kind, bool held)
    {
        var t = await TeamAsync();
        await t.Core.Agents.LeaveAsync(t["tl-2"]);
        await t.H.Store.WriteAsync(async s =>
        {
            var lead = await s.Agents.GetAsync(t.ProjectId, "tl");
            await s.Agents.UpdateAsync(lead! with { CliKind = kind });
            await s.Usage.HoldAsync(t.ProjectId, "@claude", new UsageHold("limit", null));
            return 0;
        }, TestContext.Current.CancellationToken);

        var usage = await t.Core.Usage.GetAsync(t["human"], TestContext.Current.CancellationToken);
        Assert.Equal(held, usage.Agents["tl"].Holds.Count > 0);
        Assert.Equal(held ? PermissionState.Human : PermissionState.Lead, (await AskAsync(t)).State);
    }
}
