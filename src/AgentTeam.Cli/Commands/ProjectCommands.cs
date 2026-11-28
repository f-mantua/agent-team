using System.CommandLine;
using AgentTeam.Cli.Output;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>Risultato di `team status --json`.</summary>
public sealed record StatusResult(string Server, HealthDto Health, ProjectRef Project, string Agent, IReadOnlyList<TeamDto> Teams);

/// <summary>Comandi su istanza e progetto: projects, status.</summary>
public static class ProjectCommands
{
    public static IEnumerable<Command> Build(CommandFactory f)
    {
        yield return Projects(f);
        yield return Status(f);
    }

    private static Command Projects(CommandFactory f) =>
        f.Create("projects", "Elenca i progetti dell'istanza", async (ctx, ct) =>
        {
            using var api = ctx.Anonymous();
            var projects = await api.ListProjectsAsync(ct);
            ctx.Printer.Result(projects, () =>
            {
                if (projects.Count == 0)
                {
                    ctx.Printer.Line("Nessun progetto. Creane uno con `team init`.");
                }
                foreach (var p in projects)
                {
                    ctx.Printer.Line($"{p.Id}  {p.Name,-24} board={Printer.Lower(p.Board.Provider)}" + (p.RootPath is null ? "" : $"  {p.RootPath}"));
                }
            });
            return 0;
        });

    private static Command Status(CommandFactory f) =>
        f.Create("status", "Stato di server, progetto, team e membri", async (ctx, ct) =>
        {
            HealthDto health;
            using (var anonymous = ctx.Anonymous())
            {
                health = await anonymous.HealthAsync(ct);
            }
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var teams = await api.ListTeamsAsync(project.Id, ct);
                var status = new StatusResult(api.ServerUrl, health, project, ctx.Agent, teams);
                ctx.Printer.Result(status, () =>
                {
                    ctx.Printer.Line($"Server:   {api.ServerUrl} ({health.Status}, versione {health.Version}, protocollo {health.ProtocolVersion})");
                    ctx.Printer.Line($"Progetto: {project.Name} ({project.Id})");
                    ctx.Printer.Line($"Tu:       {ctx.Agent}");
                    foreach (var team in teams)
                    {
                        ctx.Printer.Line();
                        ctx.Printer.Line($"Team {team.Name} (lead: {team.Lead ?? "—"})");
                        foreach (var member in team.Members)
                        {
                            ctx.Printer.Line("  " + AgentCommands.FormatAgent(member));
                        }
                    }
                });
            }
            return 0;
        });
}
