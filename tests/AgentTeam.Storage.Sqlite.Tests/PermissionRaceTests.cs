using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Core.Domain;

namespace AgentTeam.Storage.Sqlite.Tests;

/// <summary>010: the human's block and the end of the undo window at the same moment, on the real store.</summary>
public sealed class PermissionRaceTests : IDisposable
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly TempDataDir _dir = new();
    private readonly SqliteTeamStore _store;

    public PermissionRaceTests() => _store = new SqliteTeamStore(_dir.Path);

    public void Dispose()
    {
        _store.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public async Task A_block_and_the_end_of_the_window_at_once_leave_one_outcome()
    {
        var time = new Clock();
        var core = new TeamCore(_store, time);
        var init = await core.Projects.InitAsync(new InitProjectRequest { Name = "shop", RootPath = "/tmp/shop" });
        var project = init.Project.Id;
        var human = await core.Agents.ResolveAsync(project, init.HumanToken);
        async Task<Agent> JoinAsync(string name, string role) => await core.Agents.ResolveAsync(project,
            (await core.Agents.JoinAsync(project, new JoinRequest { Name = name, Role = role, Team = "default", CliKind = CliKind.Claude })).Token);
        var dev = await JoinAsync("dev", "dev");
        var lead = await JoinAsync("tl", "lead");

        // At least 20 rounds, then on until each side has won once: else it would not be a race.
        var outcomes = new HashSet<PermissionState>();
        for (var i = 0; i < 20 || (i < 500 && outcomes.Count < 2); i++)
        {
            await core.Agents.SetStatusAsync(lead, AgentStatus.Busy);
            var p = await core.Permissions.CreateAsync(dev, new CreatePermissionRequest
            {
                Tool = "Bash", Request = "make tools", Route = PermissionRoute.Lead, Reason = "not in the rules",
            });
            await core.Permissions.AnswerAsync(lead, p.Id, PermissionVerdict.Approve, "needed");
            time.Now += TimeSpan.FromSeconds(30);

            var pollFirst = i % 2 == 0;
            async Task<PermissionState> PollAsync() => (await core.Permissions.GetAsync(dev, p.Id)).State;
            var early = pollFirst ? Task.Run(PollAsync) : null;
            var block = Task.Run(async () =>
            {
                try
                {
                    return (await core.Permissions.AnswerAsync(human, p.Id, PermissionVerdict.Block, null)).State;
                }
                catch (TeamException e) when (e.Code == ErrorCodes.AlreadyAnswered)
                {
                    return PermissionState.Allowed;
                }
            });
            var states = await Task.WhenAll(block, early ?? Task.Run(PollAsync));

            Assert.Contains(states[0], new[] { PermissionState.Allowed, PermissionState.Blocked });
            Assert.Equal(states[0], states[1]);
            Assert.Equal(states[0], (await core.Permissions.GetAsync(dev, p.Id)).State);
            outcomes.Add(states[0]);
        }
        Assert.Equal(2, outcomes.Count);
    }
}
