using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests.Services;

public class TaskClaimConcurrencyTests
{
    [Fact]
    public async Task Ten_concurrent_claims_have_exactly_one_winner()
    {
        var members = Enumerable.Range(1, 10).Select(i => ($"dev-{i}", "dev", "default")).ToArray();
        var t = await Team1.CreateAsync(members);
        var task = await t.Core.Tasks.CreateAsync(t["human"], new CreateTaskRequest { Title = "Contended" });

        var attempts = members.Select(m => Task.Run(async () =>
        {
            try
            {
                return (Agent: m.Item1, Error: (string?)null, Result: await t.Core.Tasks.ClaimAsync(t[m.Item1], task.Number));
            }
            catch (TeamException ex)
            {
                return (Agent: m.Item1, Error: ex.Code, Result: (TaskDto?)null);
            }
        }));
        var results = await Task.WhenAll(attempts);

        var winner = Assert.Single(results, r => r.Error is null);
        Assert.All(results.Where(r => r.Error is not null), r => Assert.Equal(ErrorCodes.TaskAlreadyClaimed, r.Error));
        Assert.Equal(winner.Agent, (await t.Core.Tasks.GetAsync(t["human"], task.Number)).Assignee);
    }
}
