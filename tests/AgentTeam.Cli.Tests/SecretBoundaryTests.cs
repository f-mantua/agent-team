using AgentTeam.Cli.Config;
using AgentTeam.Cli.Output;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;
using AgentTeam.Core.Services;
using AgentTeam.Server.Rest;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace AgentTeam.Cli.Tests;

public sealed class SecretBoundaryTests : IDisposable
{
    private readonly string home = Directory.CreateTempSubdirectory().FullName;
    private readonly string token = new TokenService().NewToken();

    [Fact]
    public void Child_output_and_errors_are_safe_before_rotation_upload_and_restart()
    {
        var files = RunnerFiles.For(home, "01P", "dev") with { LogLimitBytes = 1 };
        var upload = "";
        files.LogObserver = entry => upload += entry.ToJsonString();
        files.LogCli(1, $"Bearer {token}", false);
        files.LogCli(1, $"invite={token}", true);
        files.WriteState(new RunnerState
        {
            Agent = "dev", ProjectId = "01P", Cli = "codex", Pid = 1, Since = DateTimeOffset.UtcNow,
            State = default, SessionId = "session", LastError = $"failed {token}"
        });
        Assert.DoesNotContain(token, upload);
        foreach (var path in files.LogFiles().Append(files.StatePath))
            Assert.DoesNotContain(token, File.ReadAllText(path));
        Assert.StartsWith("failed ", files.ReadState()!.LastError);
    }

    [Fact]
    public void Message_in_child_prompt_omits_invite()
    {
        var prompt = Prompts.MessagesBlock([new MessageDto
        {
            Id = "01A", ProjectId = "01P", From = "human", To = ["dev"], Thread = "t",
            Type = MessageType.Task, Body = $"invite={token}", CreatedAt = DateTimeOffset.UtcNow
        }]);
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
        var agent = new RunnerAgent("01P", "http://localhost",
            new AgentSpec { Name = "dev", Role = "dev", Cli = "claude", Workdir = home });
        var invocation = new CliInvocation("claude", [flag, token], home, new Dictionary<string, string>());
        Assert.DoesNotContain(token, RunnerEnvironment.Apply(invocation, RunnerFiles.For(home, "01P", "dev"), agent).Arguments);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Cli_errors_omit_credentials(bool json)
    {
        using var output = new StringWriter();
        var env = new CliEnvironment { CurrentDirectory = home, UserHome = home, Out = output, Error = output };
        new Printer(env, json).Error(new CliException(ErrorCodes.ValidationError, token, new() { ["value"] = token }));
        Assert.DoesNotContain(token, output.ToString());
    }

    [Fact]
    public async Task Server_logs_and_problem_details_omit_request_values()
    {
        var context = new DefaultHttpContext();
        context.Request.Path = "/" + token;
        using var body = new MemoryStream();
        context.Response.Body = body;
        var logger = new Recorder();
        await new ErrorMapping(_ => throw new IOException(token), logger).InvokeAsync(context);
        Assert.DoesNotContain(token, logger.Output);
        await new ErrorMapping(_ => throw new BadHttpRequestException(token), logger).InvokeAsync(context);
        Assert.DoesNotContain(token, System.Text.Encoding.UTF8.GetString(body.ToArray()));
    }

    [Fact]
    public void Credential_directory_files_and_locks_are_private()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Path.Combine(home, "data");
        new CredentialStore(dir).Save("01P", "dev", token, "https://localhost");
        using var server = AgentTeam.Storage.Sqlite.InstanceLock.Serve(dir);
        var rw = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        Assert.Equal(rw | UnixFileMode.UserExecute, File.GetUnixFileMode(dir));
        foreach (var path in Directory.GetFiles(dir)) Assert.Equal(rw, File.GetUnixFileMode(path));
    }

    private sealed class Recorder : ILogger<ErrorMapping>
    {
        public string Output { get; private set; } = "";
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> format)
            => Output += format(state, ex) + ex;
    }

    public void Dispose() => Directory.Delete(home, true);
}
