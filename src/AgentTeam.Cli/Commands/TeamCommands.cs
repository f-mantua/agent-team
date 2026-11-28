using System.CommandLine;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>`team team …`: gestione dei team del progetto.</summary>
public static class TeamCommands
{
    public static Command Build(CommandFactory f)
    {
        var team = new Command("team", "Gestione dei team del progetto");
        team.Add(Create(f));
        return team;
    }

    private static Command Create(CommandFactory f)
    {
        var name = new Argument<string>("nome") { Description = "Nome del team" };
        var lead = new Option<string?>("--lead") { Description = "Agente lead del team (deve già esistere)" };
        var command = f.Create("create", "Crea un team", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var created = await api.CreateTeamAsync(project.Id,
                    new CreateTeamRequest { Name = ctx.Parse.GetValue(name)!, Lead = ctx.Parse.GetValue(lead) }, ct);
                ctx.Printer.Result(created, () => ctx.Printer.Line(
                    $"Team {created.Name} creato (lead: {created.Lead ?? "—"}). Gli agenti si uniscono con `team join <nome> --role <ruolo> --team {created.Name}`."));
            }
            return 0;
        });
        command.Add(name);
        command.Add(lead);
        return command;
    }
}

