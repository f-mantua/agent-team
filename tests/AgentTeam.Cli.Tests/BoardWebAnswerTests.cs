using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests;

/// <summary>007 T015 (contracts/cli.md): `team board --web --answer`, `--answer-hours`, revoke, and `team answer` errors.</summary>
public class BoardWebAnswerTests
{
    [Fact]
    public async Task Board_web_answer_prints_the_link_with_both_tokens_and_when_the_answer_link_ends()
    {
        await using var h = await CliHarness.StartAsync();
        var pid = await h.SetupProjectAsync();

        var res = await h.RunAsync("board", "--web", "--answer", "--no-open");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Matches($@"/board/{pid}#token=\S+&answer=\S+", res.Out);
        Assert.Contains("Answer link valid until ", res.Out);
        Assert.Contains("(revoke: team board --web --revoke).", res.Out);
    }

    [Fact]
    public async Task Board_web_answer_json_has_the_answer_token_for_eight_hours_by_default_or_the_given_hours()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();

        var byDefault = (await h.RunAsync("board", "--web", "--answer", "--no-open", "--json")).Json<BoardAccessDto>();
        var twoHours = (await h.RunAsync("board", "--web", "--answer", "--answer-hours", "2", "--no-open", "--json")).Json<BoardAccessDto>();

        Assert.False(string.IsNullOrEmpty(byDefault.AnswerToken));
        Assert.InRange(byDefault.AnswerExpiresAt!.Value - DateTimeOffset.UtcNow, TimeSpan.FromHours(7.9), TimeSpan.FromHours(8.1));
        Assert.InRange(twoHours.AnswerExpiresAt!.Value - DateTimeOffset.UtcNow, TimeSpan.FromHours(1.9), TimeSpan.FromHours(2.1));
    }

    [Fact]
    public async Task Board_web_without_answer_has_no_answer_link()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();

        var res = await h.RunAsync("board", "--web", "--no-open");

        Assert.DoesNotContain("answer", res.Out, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("169")]
    [InlineData("-3")]
    public async Task Answer_hours_outside_1_to_168_exit_2(string hours)
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();

        var res = await h.RunAsync("board", "--web", "--answer", "--answer-hours", hours, "--no-open");

        Assert.Equal(2, res.ExitCode);
        Assert.Contains("--answer-hours must be between 1 and 168", res.Error);
    }

    [Fact]
    public async Task Answer_hours_without_answer_and_answer_without_web_exit_2()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();

        var hours = await h.RunAsync("board", "--web", "--answer-hours", "4", "--no-open");
        var noWeb = await h.RunAsync("board", "--answer");

        Assert.Equal(2, hours.ExitCode);
        Assert.Contains("--answer-hours is only valid with --answer", hours.Error);
        Assert.Equal(2, noWeb.ExitCode);
        Assert.Contains("--answer is only valid with --web", noWeb.Error);
    }

    [Fact]
    public async Task Revoke_mentions_answer_links()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.RunAsync("board", "--web", "--answer", "--no-open");

        var res = await h.RunAsync("board", "--web", "--revoke");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Contains("Revoked all board links and answer links of project shop.", res.Out);
    }

    [Fact]
    public async Task Answering_twice_as_human_exits_1_with_who_and_when()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("be-dev");
        var question = (await h.RunAsync("--as", "be-dev", "send", "human", "may I?", "--type", "question", "--json")).Json<MessageDto>();
        Assert.Equal(0, (await h.RunAsync("answer", question.Id, "yes")).ExitCode);

        var second = await h.RunAsync("answer", question.Id, "no");

        Assert.Equal(5, second.ExitCode);
        Assert.Contains($"error[already_answered]: question {question.Id} was already answered by human at ", second.Error);
    }

    [Fact]
    public async Task Answering_an_expired_question_as_human_exits_with_question_expired()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("be-dev");
        var question = (await h.RunAsync("--as", "be-dev", "send", "human", "may I?", "--type", "question", "--json")).Json<MessageDto>();
        await h.RunAsync("--as", "be-dev", "send", "human", ExpiryNotice.Body(question.Id), "--type", "status", "--reply-to", question.Id);

        var res = await h.RunAsync("answer", question.Id, "yes");

        Assert.Equal(5, res.ExitCode);
        Assert.Contains($"error[question_expired]: question {question.Id} expired at ", res.Error);
    }
}
