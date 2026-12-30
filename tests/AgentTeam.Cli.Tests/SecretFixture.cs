using AgentTeam.Cli.Output;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;
using AgentTeam.Core.Services;
using AgentTeam.Server.Rest;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentTeam.Cli.Tests;

public abstract class SecretFixture : IDisposable
{
    protected readonly TempDirs dirs = new();
    protected readonly string token = NewCredential();
    internal static string NewCredential() => "A2b" + new TokenService().NewToken()[3..];
    protected RunnerFiles Files => RunnerFiles.For(dirs.DataDir, "01P", "dev");
    protected RunnerAgent Agent => new("01P", "http://localhost",
        new AgentSpec { Name = "dev", Role = "dev", Cli = "claude", Workdir = dirs.Project });

    protected static RunnerState State(string? error = null) => new()
    {
        Agent = "dev", ProjectId = "01P", Cli = "codex", Pid = 1, Since = DateTimeOffset.UtcNow,
        State = default, SessionId = "session", LastError = error
    };

    protected static string Prompt(string body, string thread = "t") => Prompts.MessagesBlock([new MessageDto
    {
        Id = "01A", ProjectId = "01P", From = "human", To = ["dev"], Thread = thread,
        Type = MessageType.Task, Body = body, CreatedAt = DateTimeOffset.UtcNow
    }]);

    protected CliInvocation Apply(params string[] args) => RunnerEnvironment.Apply(
        new CliInvocation("claude", args, dirs.Project, new Dictionary<string, string>()), Files, Agent);

    protected string CliError(string message, bool json)
    {
        using var output = new StringWriter();
        var env = Cli.Offline(dirs) with { Out = output, Error = output };
        new Printer(env, json).Error(new CliException(ErrorCodes.ValidationError, message, new() { ["value"] = message }));
        return output.ToString();
    }

    protected async Task<string> RestErrorAsync(Exception error, ILogger<ErrorMapping>? logger = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = "/" + token;
        using var body = new MemoryStream();
        context.Response.Body = body;
        await new ErrorMapping(_ => throw error, logger ?? NullLogger<ErrorMapping>.Instance).InvokeAsync(context);
        return System.Text.Encoding.UTF8.GetString(body.ToArray());
    }

    public void Dispose() => dirs.Dispose();
}
