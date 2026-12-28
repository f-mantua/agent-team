using System.CommandLine;
using AgentTeam.Cli.Client;
using AgentTeam.Cli.Runner;
using AgentTeam.Cli.Runner.Permit;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>
/// `team permit --mcp | --copilot-hook` (specs/005 contracts/permit.md): run by an agent CLI started by `team up`,
/// not by people. Asks `human` about actions outside the agent's allow rules.
/// </summary>
public static class PermitCommand
{
    public const string RunnerVariable = "AGENT_TEAM_RUNNER";
    public const string RunnerDirVariable = "AGENT_TEAM_RUNNER_DIR";

    public static Command Build(CommandFactory f)
    {
        var mcp = new Option<bool>("--mcp") { Description = "MCP stdio server with the approve tool (Claude Code --permission-prompt-tool)" };
        var hook = new Option<bool>("--copilot-hook") { Description = "Copilot CLI permissionRequest hook: request on stdin, verdict on stdout" };
        var claude = new Option<bool>("--claude-hook") { Description = "Claude Code PreToolUse hook: action on stdin, `ask` on stdout when it is for the human" };
        var command = f.Create("permit", "Permission requests of agent CLIs started by `team up` (used by the CLIs, not by people)", async (ctx, ct) =>
        {
            var asMcp = ctx.Parse.GetValue(mcp);
            var asClaudeHook = ctx.Parse.GetValue(claude);
            if (new[] { asMcp, asClaudeHook, ctx.Parse.GetValue(hook) }.Count(m => m) != 1)
            {
                throw new CliException(ErrorCodes.ValidationError, "Use exactly one of --mcp, --copilot-hook or --claude-hook.", new() { ["field"] = "mode" });
            }
            var env = ctx.Env;
            if (asClaudeHook)
            {
                using var stdin = new StreamReader(env.OpenStandardInput());
                var reply = await ClaudeHookReply.RunAsync(await stdin.ReadToEndAsync(ct),
                    () => env.Variable(RunnerDirVariable) is { Length: > 0 } dir ? RunnerFiles.At(dir, env.Time).ReadAgent()?.Agent : null, Classifier.Limit);
                if (reply is not null)
                {
                    await env.Out.WriteLineAsync(reply);
                }
                return 0;
            }
            if (asMcp)
            {
                await PermitMcpServer.RunAsync(env.OpenStandardInput(), env.OpenStandardOutput(),
                    c => OpenAsync(ctx, "claude", c), env.CurrentDirectory, ct);
                return 0;
            }
            // The hook runs for every Copilot session of the user: outside a runner it does nothing.
            if (env.Variable(RunnerVariable) != "1")
            {
                return 0;
            }
            string input;
            using (var reader = new StreamReader(env.OpenStandardInput()))
            {
                input = await reader.ReadToEndAsync(ct);
            }
            // The verdict is printed (and flushed) before the expired notice is sent (PR #14 second review).
            await CopilotHook.RunAsync(input, c => OpenAsync(ctx, "copilot", c), async output =>
            {
                await env.Out.WriteLineAsync(output);
                await env.Out.FlushAsync(ct);
            }, ct);
            return 0;
        });
        command.Add(mcp);
        command.Add(hook);
        command.Add(claude);
        return command;
    }

    /// <summary>
    /// The agent and the server to ask: from the runner's agent.json (AGENT_TEAM_RUNNER_DIR) when there is one,
    /// otherwise the current agent (--as / TEAM_AGENT) in the current project with default timeouts.
    /// </summary>
    static async Task<PermitSession> OpenAsync(CommandContext ctx, string cli, CancellationToken ct)
    {
        var env = ctx.Env;
        var files = env.Variable(RunnerDirVariable) is { Length: > 0 } dir ? RunnerFiles.At(dir, env.Time) : null;
        IPermitJournal journal = files is null ? NoJournal.Instance : new RunnerJournal(files);
        if (files?.ReadAgent() is { } runner)
        {
            var token = ctx.Credentials.Get(runner.ProjectId, runner.Agent.Name, runner.ServerUrl)
                ?? throw new CliException(ErrorCodes.Unauthorized, $"No token for agent '{runner.Agent.Name}' in project {runner.ProjectId}.");
            var api = TeamApiClient.Create(env, runner.ServerUrl, token);
            return PermitSession.Create(api, runner.ProjectId, runner.Agent, journal, env.Time, env.PollInterval);
        }
        var (client, project) = await ctx.AuthenticatedAsync(ct);
        var agent = new AgentSpec { Name = ctx.Agent, Role = "", Cli = cli, Workdir = env.CurrentDirectory };
        return PermitSession.Create(client, project.Id, agent, journal, env.Time, env.PollInterval);
    }
}
