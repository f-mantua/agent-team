using System.Text.Json;
using System.Text.Json.Nodes;
using AgentTeam.Cli.Output;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Services;
using AgentTeam.Server.Mcp;
using AgentTeam.Server.Rest;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentTeam.Cli.Tests;

/// <summary>QA probes for T-78: what stands beside a secret must not keep it, and ordinary words must stay.</summary>
public sealed class QaSecrets78Tests : IDisposable
{
    const string TestName = "Doctor_reports_a_cli_older_than_the_minimum"; // a real test of this repository, 43 characters

    readonly TempDirs dirs = new();
    readonly string token = new TokenService().NewToken();

    public void Dispose() => dirs.Dispose();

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
    public void The_log_of_a_runner(string beside, string text)
    {
        var files = RunnerFiles.For(dirs.DataDir, "01P", "dev");
        files.LogCli(1, With(text), false);
        files.LogCli(1, JsonSerializer.Serialize(new { type = "result", result = With(text) }), false); // as Claude prints it
        files.LogEvent("turn_failed", new JsonObject { ["error"] = With(text) });
        Clean($"log.jsonl with {beside}", string.Concat(files.LogFiles().Select(File.ReadAllText)));
    }

    [Theory]
    [MemberData(nameof(Around))]
    public void The_state_of_a_runner(string beside, string text)
    {
        var files = RunnerFiles.For(dirs.DataDir, "01P", "dev");
        files.WriteState(new RunnerState { Agent = "dev", ProjectId = "01P", Cli = "codex", Pid = 1, Since = DateTimeOffset.UtcNow, State = default, SessionId = "s", LastError = With(text) });
        Clean($"state.json with {beside}", File.ReadAllText(files.StatePath));
    }

    [Theory]
    [MemberData(nameof(Around))]
    public void The_prompt_on_the_command_line(string beside, string text) => Clean($"the prompt with {beside}", Prompt(With(text)));

    [Theory]
    [MemberData(nameof(Around))]
    public async Task The_errors_of_the_command_line_and_of_the_server(string beside, string text)
    {
        foreach (var json in new[] { false, true })
        {
            using var output = new StringWriter();
            var env = new CliEnvironment { CurrentDirectory = dirs.Project, UserHome = dirs.Home, Out = output, Error = output };
            new Printer(env, json).Error(new CliException(ErrorCodes.ValidationError, With(text), new() { ["value"] = With(text) }));
            Clean($"an error of team (json {json}) with {beside}", output.ToString());
        }
        Clean($"an MCP error with {beside}", JsonSerializer.Serialize(McpErrors.Error(new TeamErrorDto { Code = ErrorCodes.ValidationError, Message = With(text) }).Content));
        var context = new DefaultHttpContext();
        using var body = new MemoryStream();
        context.Response.Body = body;
        await new ErrorMapping(_ => throw new TeamException(ErrorCodes.ValidationError, With(text)), NullLogger<ErrorMapping>.Instance).InvokeAsync(context);
        Clean($"a REST error with {beside}", System.Text.Encoding.UTF8.GetString(body.ToArray()));
    }

    static string Prompt(string body, string thread = "t") => Prompts.MessagesBlock([new MessageDto
    {
        Id = "01A", ProjectId = "01P", From = "human", To = ["dev"], Thread = thread, Type = MessageType.Task, Body = body, CreatedAt = DateTimeOffset.UtcNow,
    }]);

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
        var agent = new RunnerAgent("01P", "http://localhost", new AgentSpec { Name = "dev", Role = "dev", Cli = "claude", Workdir = dirs.Project });
        var invocation = new CliInvocation("claude", ["--allowedTools", argument], dirs.Project, new Dictionary<string, string>());
        var problem = Record.Exception(() => RunnerEnvironment.Apply(invocation, RunnerFiles.For(dirs.DataDir, "01P", "dev"), agent));
        Assert.True(problem is null, $"{what}: {problem?.Message}");
    }

    /// <summary>How often a real token would pass a rule that also wants a digit, a small and a capital letter.</summary>
    [Fact]
    public void Tokens_nearly_always_have_a_digit_and_both_kinds_of_letter()
    {
        var service = new TokenService();
        var without = Enumerable.Range(0, 100_000).Select(_ => service.NewToken()).Count(t => !(t.Any(char.IsAsciiDigit) && t.Any(char.IsAsciiLetterLower) && t.Any(char.IsAsciiLetterUpper)));
        TestContext.Current.TestOutputHelper!.WriteLine($"QA {without} of 100000 tokens lack one");
        Assert.InRange(without, 0, 200);
    }

    [Fact]
    public void Every_file_of_a_runner_is_for_its_owner_only()
    {
        if (OperatingSystem.IsWindows()) return;
        var files = RunnerFiles.For(dirs.DataDir, "01P", "dev") with { LogLimitBytes = 200 };
        using var runner = files.TryLockRunner();
        using var session = files.TryLockSession();
        for (var i = 0; i < 5; i++) files.LogCli(1, new string('x', 100), false);
        files.WriteState(new RunnerState { Agent = "dev", ProjectId = "01P", Cli = "codex", Pid = 1, Since = DateTimeOffset.UtcNow, State = default, SessionId = "s" });
        files.WriteAgent(new RunnerAgent("01P", "http://localhost", new AgentSpec { Name = "dev", Role = "dev", Cli = "claude", Workdir = dirs.Project }));
        const UnixFileMode Others = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
        Assert.Equal(UnixFileMode.None, File.GetUnixFileMode(files.Directory) & Others);
        var open = new List<string>();
        foreach (var file in Directory.EnumerateFiles(dirs.DataDir, "*", SearchOption.AllDirectories))
        {
            var mode = File.GetUnixFileMode(file);
            TestContext.Current.TestOutputHelper!.WriteLine($"QA {Path.GetFileName(file)} {mode}");
            if ((mode & Others) != 0) open.Add($"{Path.GetFileName(file)} {mode}");
        }
        Assert.Empty(open);
    }
}
