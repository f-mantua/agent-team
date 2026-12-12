using System.CommandLine;
using AgentTeam.Cli.Output;
using AgentTeam.Cli.Config;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>Agent commands: join, members, busy, idle, leave.</summary>
public static class AgentCommands
{
    public static IEnumerable<Command> Build(CommandFactory f)
    {
        yield return Join(f);
        yield return Members(f);
        yield return Status(f, "busy", AgentStatus.Busy, "Signal that you are working");
        yield return Status(f, "idle", AgentStatus.Idle, "Signal that you are available");
        yield return Leave(f);
    }

    private static Command Join(CommandFactory f)
    {
        var name = new Argument<string>("name") { Description = "Agent name (e.g. dev-1)" };
        var role = new Option<string>("--role") { Description = "Role: lead, dev, tester, reviewer or custom", Required = true };
        var team = new Option<string?>("--team") { Description = "Team (default: default)" };
        var cli = new Option<string>("--cli") { Description = "The agent's CLI: copilot, claude, codex, other", DefaultValueFactory = _ => "other" };
        var command = f.Create("join", "Join the project as an agent (saves the token)", async (ctx, ct) =>
        {
            var kind = Parsing.Enum(ctx.Parse.GetValue(cli)!, "--cli", CliKind.Copilot, CliKind.Claude, CliKind.Codex, CliKind.Other);
            // HOTFIX-005: inside an agent session only the agent itself joins (re-joining another is acting as it).
            if (Identity.AgentSessionRefusal(ctx.Parse.GetValue(name), ctx.Env) is { } refusal)
            {
                throw new CliException(ErrorCodes.ValidationError, refusal + ".", new() { ["field"] = "name" });
            }
            var project = await ctx.ResolveProjectAsync(ct);
            using var api = ctx.Anonymous();
            var res = await api.JoinAsync(project.Id, new JoinRequest
            {
                Name = ctx.Parse.GetValue(name)!,
                Role = ctx.Parse.GetValue(role)!,
                Team = ctx.Parse.GetValue(team),
                CliKind = kind,
            }, ct);
            ctx.Credentials.Save(project.Id, res.Agent.Name, res.Token);
            ctx.Printer.Result(res, () =>
            {
                var verb = res.Resumed ? "Session resumed" : "Joined";
                ctx.Printer.Line($"{verb}: {res.Agent.Address} (role {res.Agent.Role}, cli {Printer.Lower(res.Agent.CliKind)}) in project {project.Name}.");
                ctx.Printer.Line($"Token saved to {ctx.Credentials.FilePath}. In subsequent commands use --as {res.Agent.Name}.");
            });
            return 0;
        });
        command.Add(name);
        command.Add(role);
        command.Add(team);
        command.Add(cli);
        return command;
    }

    private static Command Members(CommandFactory f)
    {
        var team = new Option<string?>("--team") { Description = "Only members of this team" };
        var command = f.Create("members", "List the project's agents", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var agents = await api.ListAgentsAsync(project.Id, ctx.Parse.GetValue(team), ct);
                ctx.Printer.Result(agents, () =>
                {
                    foreach (var a in agents)
                    {
                        ctx.Printer.Line(FormatAgent(a));
                    }
                });
            }
            return 0;
        });
        command.Add(team);
        return command;
    }

    public static string FormatAgent(AgentDto a) =>
        $"{a.Address,-28} {a.Role,-10} {Printer.Lower(a.CliKind),-8} {Printer.Lower(a.Status)}";

    private static Command Status(CommandFactory f, string name, AgentStatus status, string description) =>
        f.Create(name, description, async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var agent = await api.SetStatusAsync(project.Id, status, ct);
                ctx.Printer.Result(agent, () => ctx.Printer.Line($"{agent.Address} is now {Printer.Lower(agent.Status)}."));
            }
            return 0;
        });

    private static Command Leave(CommandFactory f) =>
        f.Create("leave", "Leave the project (the inbox is kept: a new join resumes it)", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                await api.LeaveAsync(project.Id, ct);
                ctx.Printer.Result(new { agent = ctx.Agent, left = true },
                    () => ctx.Printer.Line($"{ctx.Agent} left project {project.Name}."));
            }
            return 0;
        });
}
