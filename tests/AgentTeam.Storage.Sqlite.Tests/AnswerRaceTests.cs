using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Core.Domain;

namespace AgentTeam.Storage.Sqlite.Tests;

/// <summary>Two decisions about the same thing at the same moment, on the real store: one of them counts.</summary>
public sealed class AnswerRaceTests : IDisposable
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly TempDataDir _dir = new();
    private readonly SqliteTeamStore _store;
    private readonly Clock _time = new();
    private readonly TeamCore _core;

    public AnswerRaceTests()
    {
        _store = new SqliteTeamStore(_dir.Path);
        _core = new TeamCore(_store, _time);
    }

    public void Dispose()
    {
        _store.Dispose();
        _dir.Dispose();
    }

    private async Task<(Agent Human, Agent Dev, Agent Lead)> TeamAsync()
    {
        var init = await _core.Projects.InitAsync(new InitProjectRequest { Name = "shop", RootPath = "/tmp/shop" });
        var project = init.Project.Id;
        async Task<Agent> JoinAsync(string name, string role) => await _core.Agents.ResolveAsync(project,
            (await _core.Agents.JoinAsync(project, new JoinRequest { Name = name, Role = role, Team = "default", CliKind = CliKind.Claude })).Token);
        return (await _core.Agents.ResolveAsync(project, init.HumanToken), await JoinAsync("dev", "dev"), await JoinAsync("tl", "lead"));
    }

    /// <summary>010: the human's block and the end of the undo window.</summary>
    [Fact]
    public async Task A_block_and_the_end_of_the_window_at_once_leave_one_outcome()
    {
        var (human, dev, lead) = await TeamAsync();

        // At least 20 rounds, then on until each side has won once: else it would not be a race.
        var outcomes = new HashSet<PermissionState>();
        for (var i = 0; i < 20 || (i < 500 && outcomes.Count < 2); i++)
        {
            await _core.Agents.SetStatusAsync(lead, AgentStatus.Busy);
            var p = await _core.Permissions.CreateAsync(dev, new CreatePermissionRequest
            {
                Tool = "Bash", Request = "make tools", Route = PermissionRoute.Lead, Reason = "not in the rules",
            });
            await _core.Permissions.AnswerAsync(lead, p.Id, PermissionVerdict.Approve, "needed");
            _time.Now += TimeSpan.FromSeconds(30);

            var pollFirst = i % 2 == 0;
            async Task<PermissionState> PollAsync() => (await _core.Permissions.GetAsync(dev, p.Id)).State;
            var early = pollFirst ? Task.Run(PollAsync) : null;
            var block = Task.Run(async () =>
            {
                try
                {
                    return (await _core.Permissions.AnswerAsync(human, p.Id, PermissionVerdict.Block, null)).State;
                }
                catch (TeamException e) when (e.Code == ErrorCodes.AlreadyAnswered)
                {
                    return PermissionState.Allowed;
                }
            });
            var states = await Task.WhenAll(block, early ?? Task.Run(PollAsync));

            Assert.Contains(states[0], new[] { PermissionState.Allowed, PermissionState.Blocked });
            Assert.Equal(states[0], states[1]);
            Assert.Equal(states[0], (await _core.Permissions.GetAsync(dev, p.Id)).State);
            outcomes.Add(states[0]);
        }
        Assert.Equal(2, outcomes.Count);
    }

    /// <summary>012 (SC-002): the human in the recipient's place, and the recipient.</summary>
    [Fact]
    public async Task The_human_and_the_recipient_at_once_leave_one_answer()
    {
        var (human, dev, lead) = await TeamAsync();

        var winners = new HashSet<string>();
        for (var i = 0; i < 100 || (i < 500 && winners.Count < 2); i++)
        {
            _time.Now += TimeSpan.FromMinutes(2); // the limit of messages in a minute
            var question = (await _core.Messaging.SendAsync(dev, new SendMessageRequest { To = ["tl"], Type = MessageType.Question, Body = "which port?" })).Message;
            async Task<string?> AnswerAsync(Agent by)
            {
                try
                {
                    return (await _core.Questions.AnswerAsync(by, question.Id, "5199")).From;
                }
                catch (TeamException e) when (e.Code == ErrorCodes.AlreadyAnswered)
                {
                    return null;
                }
            }

            var answers = await Task.WhenAll((i % 2 == 0 ? new[] { human, lead } : [lead, human]).Select(by => Task.Run(() => AnswerAsync(by))));

            var winner = Assert.Single(answers, a => a is not null)!;
            Assert.Equal(winner, Assert.Single(await _core.Messaging.GetThreadAsync(dev, question.Thread), m => m.Type == MessageType.Answer).From);
            winners.Add(winner);
        }
        Assert.Equal(2, winners.Count);
    }
}
