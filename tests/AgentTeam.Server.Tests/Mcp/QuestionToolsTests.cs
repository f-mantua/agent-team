using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Mcp;

public class QuestionToolsTests
{
    [Fact]
    public async Task Ask_returns_the_answer_given_with_answer_tool()
    {
        await using var app = await TestApp.StartAsync();
        var (_, dev, tester) = await app.TwoAgentsAsync();
        await using var _ = dev;
        await using var __ = tester;

        var ask = dev.CallAsync(McpToolNames.Ask, new { to = "tester", body = "Should I use Postgres?", thread = "db", timeoutSeconds = 30 });
        var question = Assert.Single((await tester.CallAsync(McpToolNames.WaitForMessages, new { timeoutSeconds = 10 })).Ok<List<MessageDto>>());
        Assert.Equal(MessageType.Question, question.Type);

        var answer = (await tester.CallAsync(McpToolNames.Answer, new { questionId = question.Id, body = "Yes" })).Ok<MessageDto>();
        Assert.Equal(MessageType.Answer, answer.Type);
        Assert.Equal(question.Id, answer.ReplyTo);

        var res = (await ask.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).Ok<AskResponse>();
        Assert.Equal(question.Id, res.Question.Id);
        Assert.Equal("Yes", res.Answer!.Body);
        Assert.Equal("db", res.Question.Thread);
    }

    [Fact]
    public async Task Ask_times_out_with_null_answer_and_validates_range()
    {
        await using var app = await TestApp.StartAsync();
        var (_, dev, tester) = await app.TwoAgentsAsync();
        await using var _ = dev;
        await using var __ = tester;

        var res = (await dev.CallAsync(McpToolNames.Ask, new { to = "tester", body = "are you there?", timeoutSeconds = 1 })).Ok<AskResponse>();
        Assert.Null(res.Answer);
        Assert.Single((await tester.CallAsync(McpToolNames.ReadInbox)).Ok<List<MessageDto>>());

        (await dev.CallAsync(McpToolNames.Ask, new { to = "tester", body = "x", timeoutSeconds = 61 })).Error(ErrorCodes.ValidationError);
        (await dev.CallAsync(McpToolNames.Ask, new { to = "tester", body = "x", timeoutSeconds = 0 })).Error(ErrorCodes.ValidationError);
        (await dev.CallAsync(McpToolNames.Ask, new { to = "ghost", body = "x", timeoutSeconds = 1 })).Error(ErrorCodes.RecipientNotFound);
    }

    [Fact]
    public async Task Answer_errors()
    {
        await using var app = await TestApp.StartAsync();
        var (_, dev, tester) = await app.TwoAgentsAsync();
        await using var _ = dev;
        await using var __ = tester;

        (await tester.CallAsync(McpToolNames.Answer, new { questionId = "01NOMESSAGE000000000000000", body = "x" })).Error(ErrorCodes.MessageNotFound);
        var info = (await dev.CallAsync(McpToolNames.SendMessage, new { to = new[] { "tester" }, type = "info", body = "fyi" })).Ok<MessageDto>();
        (await tester.CallAsync(McpToolNames.Answer, new { questionId = info.Id, body = "x" })).Error(ErrorCodes.ValidationError);
    }
}
