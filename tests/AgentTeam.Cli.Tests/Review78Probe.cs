using System.Text.Json;
using AgentTeam.Cli.Output;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;
using AgentTeam.Core.Services;

namespace AgentTeam.Cli.Tests;

/// <summary>Review of T-78: where a credential is not masked, and what is masked or refused without being one.</summary>
public sealed class Review78Probe : IDisposable
{
    readonly string _home = Directory.CreateTempSubdirectory("review78-").FullName;
    readonly string _token = "A" + new TokenService().NewToken()[1..];

    public void Dispose() => Directory.Delete(_home, recursive: true);

    string Prompt(string body) => Prompts.MessagesBlock([new MessageDto
    {
        Id = "01A", ProjectId = "01P", From = "human", To = ["dev"], Thread = "t", Type = MessageType.Task, Body = body, CreatedAt = DateTimeOffset.UtcNow,
    }]);

    [Theory]
    [InlineData("invite: {0}")]
    [InlineData("invite:\n{0}")]
    [InlineData("invite:\t{0}")]
    [InlineData("the token is \"{0}\"")]
    [InlineData("the token is '{0}'")]
    [InlineData("<{0}>")]
    public void A_prompt_masks_it(string body) => Assert.DoesNotContain(_token, Prompt(string.Format(null, body, _token)), StringComparison.Ordinal);

    [Theory]
    [InlineData("Bearer {0}")]
    [InlineData("\u001b[32m{0}\u001b[0m")]
    [InlineData("\t{0}")]
    [InlineData("https://localhost/x?u=a%3D{0}")]
    public void A_log_masks_it(string line) => AssertLog(string.Format(null, line, _token));

    [Fact]
    public void A_log_masks_it_in_the_result_of_a_tool() =>
        AssertLog(JsonSerializer.Serialize(new { type = "tool_result", content = $"$ cat admin.token\n{_token}\n" }));

    [Fact]
    public void A_log_masks_it_in_json_inside_json() =>
        AssertLog(JsonSerializer.Serialize(new { type = "tool_result", content = JsonSerializer.Serialize(new { token = _token }) }));

    void AssertLog(string line)
    {
        var files = RunnerFiles.For(_home, "01P", "dev");
        files.LogCli(1, line, false);
        Assert.DoesNotContain(_token, string.Concat(files.LogFiles().Select(File.ReadAllText)), StringComparison.Ordinal);
    }

    [Fact]
    public void An_error_as_json_masks_it()
    {
        using var output = new StringWriter();
        var env = new CliEnvironment { CurrentDirectory = _home, UserHome = _home, Out = output, Error = output };
        new Printer(env, true).Error(new CliException(ErrorCodes.ValidationError, $"wrong token \"{_token}\""));
        Assert.DoesNotContain(_token, output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_name_of_a_test_is_not_a_credential() =>
        Assert.Contains("Hostile_question_text_is_shown_as_text_only", Prompt("red: Hostile_question_text_is_shown_as_text_only"), StringComparison.Ordinal);

    [Fact]
    public void An_allow_rule_or_a_folder_with_a_long_name_does_not_stop_the_agent()
    {
        var folder = "/home/x/" + new string('a', 20) + "-" + new string('b', 22);
        var agent = new RunnerAgent("01P", "http://localhost", new AgentSpec { Name = "dev", Role = "dev", Cli = "claude", Workdir = _home });
        RunnerEnvironment.Apply(new CliInvocation("claude", ["--add-dir", folder], _home, new Dictionary<string, string>()), RunnerFiles.For(_home, "01P", "dev"), agent);
    }
}
