using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;

namespace AgentTeam.E2E.Tests;

/// <summary>The human answers a question in dev-1's place (specs/012-answer-for-agent, SC-003 and SC-004).</summary>
public sealed class AnswerNoticeScenarioTests : FakeCliRunnerScenario
{
    private List<string> Prompts() => [.. fake.ReadLog().Where(r => r.Event == "start").Select(r => string.Join(' ', r.Argv))];

    private async Task<string> TeamAsync(params string[] args)
    {
        var res = await h.TeamAsync(dir, args);
        Assert.True(res.ExitCode == 0, res.Error);
        return res.Out;
    }

    private Task TurnsDoneAsync(int count) => Eventually(() => Prompts().Count == count
        && files!.ReadState() is { TurnInProgress: false, State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, $"{count} turns done");

    [Fact]
    public async Task An_idle_agent_spends_no_turn_and_is_told_in_the_next_one_even_after_a_server_restart()
    {
        Script();
        StartRunner();
        await Eventually(() => files!.ReadState()?.State == RunnerStatus.Waiting, "runner waiting");
        var sent = await h.TeamAsync(dir, "--as", "tester", "--json", "send", "dev-1", "which port?", "--type", "question");
        var question = sent.Json<MessageDto>().Id;
        await TurnsDoneAsync(1); // the turn that read the question and did not answer

        await TeamAsync("--as", "human", "answer", question, "5199");
        Assert.Contains("5199", await TeamAsync("--as", "tester", "inbox"), StringComparison.Ordinal);
        await Task.Delay(TimeSpan.FromSeconds(6), TestContext.Current.CancellationToken); // more than one whole wait call
        Assert.Single(Prompts());

        await h.StopServerAsync();
        await h.StartServerAsync();
        await TeamAsync("--as", "human", "send", "dev-1", "go on");
        await TurnsDoneAsync(2);
        await TeamAsync("--as", "human", "send", "dev-1", "and on");
        await TurnsDoneAsync(3);

        var prompts = Prompts();
        Assert.Contains($$"""<notices>{{"\n"}}{"question":"{{question}}",""", prompts[1], StringComparison.Ordinal);
        Assert.Contains("go on", prompts[1], StringComparison.Ordinal);
        Assert.DoesNotContain("<notices>", prompts[2], StringComparison.Ordinal);
    }
}
