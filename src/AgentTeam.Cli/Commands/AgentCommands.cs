using System.CommandLine;
using AgentTeam.Cli.Output;

namespace AgentTeam.Cli.Commands;

/// <summary>Comandi sugli agenti: join, members, busy, idle, leave.</summary>
public static class AgentCommands
{
    public static IEnumerable<Command> Build(CommandFactory f)
    {
        yield return Members(f);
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
                        ctx.Printer.Line($"{a.Address,-28} {a.Role,-10} {Printer.Lower(a.CliKind),-8} {Printer.Lower(a.Status)}");
                    }
                });
            }
            return 0;
        });
        command.Add(team);
        return command;
    }
}
