using System.Net.Http.Json;
using AgentTeam.Contracts;

namespace AgentTeam.E2E.Tests;

/// <summary>
/// 007 US1 (quickstart Q1-Q8) at the REST level against the real server: an agent's permission-style question with an
/// expiry is answered from the web with an answer token; a second answer is refused; an expired question is refused;
/// the agent receives the answer; revoking removes the answer link.
/// </summary>
public class AnswerFromWebScenarioTests
{
    [Fact]
    public async Task A_question_is_answered_once_from_the_web_with_an_answer_token_and_not_after_it_expired()
    {
        await using var h = await E2EHarness.StartAsync();
        var dir = h.NewProjectDir("shop");
        var pid = await h.InitProjectAsync(dir, "shop", ("dev-1", "dev"));
        using var dev = h.Http(h.Token(pid, "dev-1"));

        // What `team permit` asks: a question to the human in perm-<agent>, with an expiry.
        async Task<MessageDto> AskAsync(TimeSpan expiresIn) =>
            await E2EHarness.ReadAsync<MessageDto>(await dev.PostAsJsonAsync(Routes.Fill(Routes.Messages, ("projectId", pid)),
                new SendMessageRequest
                {
                    To = ["human"],
                    Type = MessageType.Question,
                    Thread = "perm-dev-1",
                    Body = "Permission request from dev-1 (claude): tool \"Bash\", input command=\"touch x\". Answer yes or no.",
                    ExpiresAt = DateTimeOffset.UtcNow + expiresIn,
                }, TeamJson.Options));
        var question = await AskAsync(TimeSpan.FromMinutes(15));
        var shortLived = await AskAsync(TimeSpan.FromSeconds(2));

        // The human asks for an answer link from the CLI.
        var access = (await h.TeamAsync(dir, "--as", "human", "--json", "board", "--web", "--answer", "--no-open")).Json<BoardAccessDto>();
        Assert.NotNull(access.AnswerToken);
        using var board = h.Http(access.Token);
        var open = await E2EHarness.ReadAsync<OpenQuestionsDto>(await board.GetAsync(Routes.Fill(Routes.QuestionsOpen, ("projectId", pid))));
        Assert.Contains(open.Questions, q => q.Question.Id == question.Id && q.Kind == OpenQuestionKind.Permission && q.ExpiresAt is not null);

        // The page answers with the answer token, from the server's own origin.
        using var web = h.Http(access.AnswerToken);
        web.DefaultRequestHeaders.Add("Origin", h.ServerUrl);
        var url = Routes.Fill(Routes.QuestionAnswer, ("projectId", pid), ("questionId", question.Id));
        var first = await web.PostAsJsonAsync(url, new AnswerRequest { Body = "yes" }, TeamJson.Options);
        Assert.Equal(201, (int)first.StatusCode);

        // The agent gets the answer from the human; a second answer is refused with who and when.
        var inbox = (await h.TeamAsync(dir, "--as", "dev-1", "--json", "inbox")).Json<List<MessageDto>>();
        var answer = Assert.Single(inbox, m => m.Type == MessageType.Answer);
        Assert.Equal(question.Id, answer.ReplyTo);
        Assert.Equal("yes", answer.Body);
        var second = await web.PostAsJsonAsync(url, new AnswerRequest { Body = "no" }, TeamJson.Options);
        Assert.Equal(409, (int)second.StatusCode);
        Assert.Equal(ErrorCodes.AlreadyAnswered, (await E2EHarness.ReadAsync<TeamErrorDto>(second)).Code);

        // An expired question cannot be answered.
        await Task.Delay(TimeSpan.FromSeconds(2.2));
        var late = await web.PostAsJsonAsync(
            Routes.Fill(Routes.QuestionAnswer, ("projectId", pid), ("questionId", shortLived.Id)), new AnswerRequest { Body = "yes" }, TeamJson.Options);
        Assert.Equal(409, (int)late.StatusCode);
        Assert.Equal(ErrorCodes.QuestionExpired, (await E2EHarness.ReadAsync<TeamErrorDto>(late)).Code);

        // Neither is open any more.
        var after = await E2EHarness.ReadAsync<OpenQuestionsDto>(await board.GetAsync(Routes.Fill(Routes.QuestionsOpen, ("projectId", pid))));
        Assert.Empty(after.Questions);

        // Revoking removes the answer link.
        Assert.Equal(0, (await h.TeamAsync(dir, "--as", "human", "board", "--web", "--revoke")).ExitCode);
        var revoked = await web.PostAsJsonAsync(url, new AnswerRequest { Body = "yes" }, TeamJson.Options);
        Assert.Equal(401, (int)revoked.StatusCode);
    }
}
