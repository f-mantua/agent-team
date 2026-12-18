using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Mcp;

/// <summary>
/// 007 T012: the at-most-once rule is for the human's answers to the human's questions. An agent has no way to
/// answer as the human over MCP, and the agents' own question/answer exchange is unchanged.
/// </summary>
public class McpAnswerOnceTests
{
    [Fact]
    public async Task An_agent_answer_to_a_question_to_the_human_does_not_close_it_for_the_human()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        var pid = init.Project.Id;
        await using var dev = await app.ConnectMcpAsync(pid);
        await using var tester = await app.ConnectMcpAsync(pid);
        await dev.JoinMcpAsync("dev-1");
        await tester.JoinMcpAsync("tester", role: "tester");
        var question = (await dev.CallAsync(McpToolNames.SendMessage, new { to = new[] { "human" }, type = "question", body = "ok to deploy?" }))
            .Ok<MessageDto>();

        var byAgent = (await tester.CallAsync(McpToolNames.Answer, new { questionId = question.Id, body = "I think so" })).Ok<MessageDto>();
        var human = app.ClientWithToken(init.HumanToken);
        var byHuman = await human.PostJsonAsync(Api.P(Routes.QuestionAnswer, pid, ("questionId", question.Id)), new AnswerRequest { Body = "yes" });

        Assert.Equal(MessageType.Answer, byAgent.Type);
        Assert.Equal(201, (int)byHuman.StatusCode);
    }

    [Fact]
    public async Task Agents_may_answer_the_same_question_to_an_agent_more_than_once()
    {
        await using var app = await TestApp.StartAsync();
        var (_, dev, tester) = await app.TwoAgentsAsync();
        await using var _ = dev;
        await using var __ = tester;
        var question = (await dev.CallAsync(McpToolNames.SendMessage, new { to = new[] { "tester" }, type = "question", body = "which port?" }))
            .Ok<MessageDto>();

        (await tester.CallAsync(McpToolNames.Answer, new { questionId = question.Id, body = "5199" })).Ok<MessageDto>();
        (await tester.CallAsync(McpToolNames.Answer, new { questionId = question.Id, body = "5200" })).Ok<MessageDto>();
    }
}
