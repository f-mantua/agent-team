using System.CommandLine;
using AgentTeam.Cli.Output;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>Comandi sugli agenti: join, members, busy, idle, leave.</summary>
public static class AgentCommands
{
    public static IEnumerable<Command> Build(CommandFactory f)
    {
        yield return Join(f);
        yield return Members(f);
        yield return Status(f, "busy", AgentStatus.Busy, "Segnala che stai lavorando");
        yield return Status(f, "idle", AgentStatus.Idle, "Segnala che sei libero");
        yield return Leave(f);
    }

    private static Command Join(CommandFactory f)
    {
        var name = new Argument<string>("nome") { Description = "Nome dell'agente (es. dev-1)" };
        var role = new Option<string>("--role") { Description = "Ruolo: lead, dev, tester, reviewer o custom", Required = true };
        var team = new Option<string?>("--team") { Description = "Team (default: default)" };
        var cli = new Option<string>("--cli") { Description = "CLI dell'agente: copilot, claude, codex, other", DefaultValueFactory = _ => "other" };
        var command = f.Create("join", "Unisciti al progetto come agente (salva il token)", async (ctx, ct) =>
        {
            var kind = Parsing.Enum(ctx.Parse.GetValue(cli)!, "--cli", CliKind.Copilot, CliKind.Claude, CliKind.Codex, CliKind.Other);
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
                var verb = res.Resumed ? "Sessione ripresa" : "Unito";
                ctx.Printer.Line($"{verb}: {res.Agent.Address} (ruolo {res.Agent.Role}, cli {Printer.Lower(res.Agent.CliKind)}) nel progetto {project.Name}.");
                ctx.Printer.Line($"Token salvato in {ctx.Credentials.FilePath}. Nei comandi successivi usa --as {res.Agent.Name}.");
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
        var team = new Option<string?>("--team") { Description = "Solo i membri di questo team" };
        var command = f.Create("members", "Elenca gli agenti del progetto", async (ctx, ct) =>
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
                ctx.Printer.Result(agent, () => ctx.Printer.Line($"{agent.Address} ora è {Printer.Lower(agent.Status)}."));
            }
            return 0;
        });

    private static Command Leave(CommandFactory f) =>
        f.Create("leave", "Lascia il progetto (l'inbox resta: un nuovo join la riprende)", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                await api.LeaveAsync(project.Id, ct);
                ctx.Printer.Result(new { agent = ctx.Agent, left = true },
                    () => ctx.Printer.Line($"{ctx.Agent} ha lasciato il progetto {project.Name}."));
            }
            return 0;
        });
}
