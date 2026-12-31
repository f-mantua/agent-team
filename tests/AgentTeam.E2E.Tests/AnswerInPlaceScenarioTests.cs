using AgentTeam.Contracts;

namespace AgentTeam.E2E.Tests;

/// <summary>
/// 012 US2 from the terminal against the real server: an agent waits for one that does not answer, the human answers in its
/// place, the asker goes on, and the late answer is refused with the human's text.
/// </summary>
public class AnswerInPlaceScenarioTests
{
    [Fact]
    public async Task The_human_answers_for_an_absent_agent_and_its_late_answer_is_refused()
    {
        await using var h = await E2EHarness.StartAsync();
        var dir = h.NewProjectDir("shop");
        var pid = await h.InitProjectAsync(dir, "shop", ("dev-1", "dev"), ("architect", "lead"));
        using var human = h.Http(h.Token(pid, "human"));
        async Task<AgentQuestionsDto> BetweenAgentsAsync() => (await E2EHarness.ReadAsync<OpenQuestionsDto>(
            await human.GetAsync(Routes.Fill(Routes.QuestionsOpen, ("projectId", pid))))).BetweenAgents!;

        // The asker waits in `team ask`; the architect never reads its inbox.
        var ask = h.TeamAsync(dir, "--as", "dev-1", "--json", "ask", "architect", "Which port?", "--wait", "60");
        AgentQuestionDto? waiting = null;
        for (var i = 0; i < 100 && waiting is null; i++)
        {
            await Task.Delay(100);
            waiting = (await BetweenAgentsAsync()).Questions.SingleOrDefault();
        }
        Assert.Equal("architect@default", Assert.Single(waiting!.Recipients).Address);

        var answer = await h.TeamAsync(dir, "--as", "human", "answer", waiting.Question.Id, "Port 5199");
        Assert.Equal(0, answer.ExitCode);
        Assert.Contains("in place of architect", answer.Out, StringComparison.Ordinal);

        var asked = await ask;
        Assert.Equal(0, asked.ExitCode);
        var received = asked.Json<AskResponse>().Answer!;
        Assert.Equal(("human", "Port 5199"), (received.From, received.Body));
        Assert.Empty((await BetweenAgentsAsync()).Questions);

        var late = await h.TeamAsync(dir, "--as", "architect", "answer", waiting.Question.Id, "Port 8080");
        Assert.NotEqual(0, late.ExitCode);
        Assert.Contains("already_answered", late.Error, StringComparison.Ordinal);
        Assert.Contains("Port 5199", late.Error, StringComparison.Ordinal);
    }
}
