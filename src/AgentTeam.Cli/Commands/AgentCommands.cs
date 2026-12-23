using System.CommandLine;
using AgentTeam.Cli.Output;
using AgentTeam.Cli.Client;
using AgentTeam.Cli.Config;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>Agent commands: join, members, busy, idle, leave.</summary>
public static class AgentCommands
{
    public static IEnumerable<Command> Build(CommandFactory f)
    {
        yield return Invite(f);
        yield return Join(f);
        yield return Members(f);
        yield return Status(f, "busy", AgentStatus.Busy, "Signal that you are working");
        yield return Status(f, "idle", AgentStatus.Idle, "Signal that you are available");
        yield return Leave(f);
    }

    private static Command Invite(CommandFactory f)
    {
        var name = new Argument<string>("name");
        var role = new Option<string>("--role") { Required = true };
        var team = new Option<string>("--team") { DefaultValueFactory = _ => "default" };
        var command = f.Create("invite", "Issue a private single-use invitation", async (ctx, ct) =>
        {
            ctx.RefuseInsideAgentSession("invite", "only the human invites agents");
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var invite = await api.InviteAsync(project.Id, new(ctx.Parse.GetValue(name)!, ctx.Parse.GetValue(role)!,
                    ctx.Parse.GetValue(team)!), ct);
                ctx.Printer.Result(invite, () => ctx.Printer.Line(invite.Invitation));
            }
            return 0;
        });
        command.Add(name);
        command.Add(role);
        command.Add(team);
        return command;
    }

    private static Command Join(CommandFactory f)
    {
        var stdin = new Option<bool>("--invite-stdin") { Description = "Read a private invitation from standard input" };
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
            var enrolling = ctx.Parse.GetValue(stdin);
            var identity = ctx.Parse.GetValue(name)!.Trim().ToLowerInvariant();
            if (enrolling && !ctx.Credentials.Trusted(project.Id, ctx.ServerUrl) &&
                (Identity.InAgentSession(ctx.Env) || ctx.ServerOption == null))
                throw new CliException(ErrorCodes.Unauthorized, "First enrollment requires an explicit trusted --server.");
            var origin = CredentialStore.Origin(ctx.ServerUrl);
            var bearer = enrolling ? null : ctx.Credentials.Get(project.Id, identity, origin);
            using var api = TeamApiClient.Create(ctx.Env, origin, bearer);
            var res = await api.JoinAsync(project.Id, new JoinRequest
            {
                Name = identity,
                Invitation = enrolling ? (await ctx.Env.In.ReadLineAsync(ct))?.Trim() : null,
                Role = ctx.Parse.GetValue(role)!,
                Team = ctx.Parse.GetValue(team),
                CliKind = kind,
            }, ct);
            ctx.Credentials.Save(project.Id, res.Agent.Name, res.Token, origin);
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
        command.Add(stdin);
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
