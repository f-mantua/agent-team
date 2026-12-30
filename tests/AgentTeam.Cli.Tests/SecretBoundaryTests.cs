using System.Text.Json;
using System.Text.Json.Nodes;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;
using AgentTeam.Core.Domain;
using AgentTeam.Server.Mcp;
using AgentTeam.Server.Rest;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace AgentTeam.Cli.Tests;

public sealed class SecretBoundaryTests : SecretFixture
{
    const string TestName = "Doctor_reports_a_cli_older_than_the_minimum"; // a real test of this repository, 43 characters

    public static TheoryData<string, string> Around => new()
    {
        { "a blank", "token @" }, { "an equals sign", "invite=@" }, { "a new line before", "The token is:\n@\nkeep it" }, { "a tab before", "token\t@" },
        { "quotes", "{\"token\":\"@\"}" }, { "single quotes", "token '@'" }, { "angle brackets", "<@>" }, { "a plus and an ampersand", "a&@&b" },
        { "a path", "http://127.0.0.1:5199/x/@" }, { "a fragment", "http://127.0.0.1:5199/board/p#token=@" }, { "an encoded url", "next=%2Fboard%23token%3D@" },
        { "a colour code", "\u001b[32m@\u001b[0m" }, { "an accent", "è@" },
    };

    string With(string text) => text.Replace("@", token, StringComparison.Ordinal);

    void Clean(string where, string output) => Assert.False(output.Contains(token, StringComparison.Ordinal), $"the token is in {where}");

    [Theory]
    [MemberData(nameof(Around))]
    public void Runner_logs_omit_credentials(string beside, string text)
    {
        var files = Files;
        files.LogCli(1, With(text), false);
        files.LogCli(1, JsonSerializer.Serialize(new { type = "result", result = With(text) }), false); // as Claude prints it
        files.LogEvent("turn_failed", new JsonObject { ["error"] = With(text) });
        Clean($"log.jsonl with {beside}", string.Concat(files.LogFiles().Select(File.ReadAllText)));
    }

    [Theory]
    [MemberData(nameof(Around))]
    public void Runner_state_omits_credentials(string beside, string text)
    {
        var files = Files;
        files.WriteState(State(With(text)));
        Clean($"state.json with {beside}", File.ReadAllText(files.StatePath));
    }

    [Theory]
    [MemberData(nameof(Around))]
    public void Command_line_prompts_omit_credentials(string beside, string text) => Clean($"the prompt with {beside}", Prompt(With(text)));

    [Theory]
    [MemberData(nameof(Around))]
    public async Task Cli_and_server_errors_omit_credentials(string beside, string text)
    {
        foreach (var json in new[] { false, true })
        {
            Clean($"CLI error (json {json}) with {beside}", CliError(With(text), json));
        }
        Clean($"an MCP error with {beside}", JsonSerializer.Serialize(McpErrors.Error(new TeamErrorDto { Code = ErrorCodes.ValidationError, Message = With(text) }).Content));
        Clean($"REST error with {beside}", await RestErrorAsync(new TeamException(ErrorCodes.ValidationError, With(text))));
    }

    [Fact]
    public void A_message_keeps_its_ordinary_words()
    {
        Assert.Equal(43, TestName.Length);
        Assert.Contains(TestName, Prompt($"{TestName} fails on main"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_thread_name_and_a_file_name_stay() // the agent answers in this thread and opens this file
    {
        const string Thread = "release-0-3-1-board-and-console-follow-ups1";
        Assert.Equal(43, Thread.Length);
        Assert.Contains(Thread, Prompt("x", Thread), StringComparison.Ordinal);
        Assert.Contains(TestName, Prompt($"see src/{TestName}.cs"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("an allow rule", "Bash(dotnet test --filter-method " + TestName + ")")]
    [InlineData("a folder", "/home/x/" + TestName + "/repo")]
    public void A_turn_starts_with_an_ordinary_long_word_in_its_arguments(string what, string argument)
    {
        Assert.True(Apply("--allowedTools", argument).Arguments.Contains(argument), $"Changed {what}");
    }

    [Theory]
    [InlineData("invite: {0}")]
    [InlineData("invite:\n{0}")]
    [InlineData("invite:\t{0}")]
    [InlineData("the token is \"{0}\"")]
    [InlineData("the token is '{0}'")]
    [InlineData("<{0}>")]
    public void Prompts_mask_quoted_or_separated_credentials(string body) => Assert.DoesNotContain(token, Prompt(string.Format(null, body, token)), StringComparison.Ordinal);

    [Theory]
    [InlineData("Bearer {0}")]
    [InlineData("\u001b[32m{0}\u001b[0m")]
    [InlineData("\t{0}")]
    [InlineData("https://localhost/x?u=a%3D{0}")]
    public void Logs_mask_credentials(string line) => AssertLog(string.Format(null, line, token));

    [Fact]
    public void Logs_mask_credentials_in_the_result_of_a_tool() =>
        AssertLog(JsonSerializer.Serialize(new { type = "tool_result", content = $"$ cat admin.token\n{token}\n" }));

    [Fact]
    public void Logs_mask_credentials_in_json_inside_json() =>
        AssertLog(JsonSerializer.Serialize(new { type = "tool_result", content = JsonSerializer.Serialize(new { token }) }));

    void AssertLog(string line)
    {
        var files = Files;
        files.LogCli(1, line, false);
        Assert.DoesNotContain(token, string.Concat(files.LogFiles().Select(File.ReadAllText)), StringComparison.Ordinal);
    }

    [Fact]
    public void Json_errors_mask_quoted_credentials()
    {
        Assert.DoesNotContain(token, CliError($"wrong token \"{token}\"", true));
    }

    [Fact]
    public void The_name_of_a_test_is_not_a_credential() =>
        Assert.Contains("Hostile_question_text_is_shown_as_text_only", Prompt("red: Hostile_question_text_is_shown_as_text_only"), StringComparison.Ordinal);

    [Fact]
    public void An_allow_rule_or_a_folder_with_a_long_name_does_not_stop_the_agent()
    {
        var folder = "/home/x/" + new string('a', 20) + "-" + new string('b', 22);
        Assert.Contains(folder, Apply("--add-dir", folder).Arguments);
    }

    [Fact]
    public void Logs_mask_credentials_as_the_name_of_a_property()
    {
        var files = Files;
        files.AppendLog(new JsonObject { ["event"] = "x", ["input"] = new JsonObject { [token] = 1 } });
        Assert.DoesNotContain(token, string.Concat(files.LogFiles().Select(File.ReadAllText)), StringComparison.Ordinal);
    }

    /// <summary>These are valid JSON: the reason is a missing field or a wrong value, not "Invalid JSON".</summary>
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"to\":[\"dev\"],\"type\":\"nonsense\",\"body\":\"x\"}")]
    [InlineData("{\"to\":5,\"type\":\"info\",\"body\":\"x\"}")]
    public async Task A_wrong_field_is_not_reported_as_invalid_json(string request)
    {
        var problem = Assert.ThrowsAny<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize<SendMessageRequest>(request, TeamJson.Options));
        var answer = await RestErrorAsync(new BadHttpRequestException("x", 400, problem));
        Assert.Contains($"Missing or wrong value in the JSON body at line {problem.LineNumber + 1}, byte {problem.BytePositionInLine + 1}.", answer);
    }

    [Fact]
    public void Child_output_and_errors_are_safe_before_rotation_upload_and_restart()
    {
        var files = Files with { LogLimitBytes = 1 };
        var upload = "";
        files.LogObserver = entry => upload += entry.ToJsonString();
        files.LogCli(1, $"Bearer {token}", false);
        files.LogCli(1, $"invite={token}", true);
        files.WriteState(State($"failed {token}"));
        Assert.DoesNotContain(token, upload);
        foreach (var path in files.LogFiles().Append(files.StatePath))
            Assert.DoesNotContain(token, File.ReadAllText(path));
        Assert.StartsWith("failed ", files.ReadState()!.LastError);
    }

    [Fact]
    public void Message_in_child_prompt_omits_invite()
    {
        var prompt = Prompt($"invite={token}");
        Assert.DoesNotContain(token, prompt);
    }

    [Fact]
    public void Browser_commands_keep_the_WSL_launcher_and_hide_tokens_elsewhere()
    {
        Assert.Equal(2, BrowserOpener.Commands($"https://localhost/board/p#token={token}", BrowserPlatform.Wsl).Count);
        foreach (var platform in Enum.GetValues<BrowserPlatform>().Where(p => p != BrowserPlatform.Wsl))
            foreach (var command in BrowserOpener.Commands($"https://localhost/board/p#token={token}", platform))
                Assert.DoesNotContain(token, string.Join(" ", command.Arguments));
    }

    [Theory]
    [InlineData("-m")]
    [InlineData("--model")]
    public void A_credential_cannot_become_a_resume_argument_or_a_model_flag(string flag)
    {
        Assert.False(CodexAdapter.IsThreadId("A" + token[1..]));
        Assert.DoesNotContain(token, Apply(flag, token).Arguments);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Cli_errors_omit_credentials(bool json)
    {
        Assert.DoesNotContain(token, CliError(token, json));
    }

    [Fact]
    public async Task Server_logs_and_problem_details_omit_request_values()
    {
        var logger = new Recorder();
        await RestErrorAsync(new IOException(token), logger);
        Assert.DoesNotContain(token, logger.Output);
        Assert.DoesNotContain(token, await RestErrorAsync(new BadHttpRequestException(token), logger));
    }

    private sealed class Recorder : ILogger<ErrorMapping>
    {
        public string Output { get; private set; } = "";
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> format)
            => Output += format(state, ex) + ex;
    }
}
