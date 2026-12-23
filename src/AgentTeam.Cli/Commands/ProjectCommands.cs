using System.CommandLine;
using AgentTeam.Cli.Output;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>Result of `team status --json`.</summary>
public sealed record StatusResult(string Server, HealthDto Health, ProjectRef Project, string Agent, IReadOnlyList<TeamDto> Teams);

/// <summary>Instance and project commands: projects, status.</summary>
public static class ProjectCommands
{
    public static IEnumerable<Command> Build(CommandFactory f)
    {
        yield return Projects(f);
        yield return Status(f);
    }

    private static Command Projects(CommandFactory f) =>
        f.Create("projects", "List the instance's projects", async (ctx, ct) =>
        {
            using var api = ctx.Administrator();
            var projects = await api.ListProjectsAsync(ct);
            ctx.Printer.Result(projects, () =>
            {
                if (projects.Count == 0)
                {
                    ctx.Printer.Line("No projects. Create one with `team init`.");
                }
                foreach (var p in projects)
                {
                    ctx.Printer.Line($"{p.Id}  {p.Name,-24} board={Printer.Lower(p.Board.Provider)}" + (p.RootPath is null ? "" : $"  {p.RootPath}"));
                }
            });
            return 0;
        });

    private static Command Status(CommandFactory f) =>
        f.Create("status", "Status of server, project, teams and members", async (ctx, ct) =>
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
                    ctx.Printer.Line($"Server:   {api.ServerUrl} ({health.Status}, version {health.Version}, protocol {health.ProtocolVersion})");
                    ctx.Printer.Line($"Project:  {project.Name} ({project.Id})");
                    ctx.Printer.Line($"You:      {ctx.Agent}");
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
