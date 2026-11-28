using System.CommandLine;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>`team team …`: management of the project's teams.</summary>
public static class TeamCommands
{
    public static Command Build(CommandFactory f)
    {
        var team = new Command("team", "Manage the project's teams");
        team.Add(Create(f));
        team.Add(Lead(f));
        return team;
    }

    private static Command Lead(CommandFactory f)
    {
        var name = new Argument<string>("team") { Description = "Team name" };
        var agent = new Argument<string>("agent") { Description = "New team lead" };
        var command = f.Create("lead", "Set a team's lead (human or a lead only)", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var updated = await api.SetTeamLeadAsync(project.Id, ctx.Parse.GetValue(name)!, ctx.Parse.GetValue(agent), ct);
                ctx.Printer.Result(updated, () => ctx.Printer.Line($"The lead of team {updated.Name} is now {updated.Lead ?? "—"}."));
            }
            return 0;
        });
        command.Add(name);
        command.Add(agent);
        return command;
    }

    private static Command Create(CommandFactory f)
    {
        var name = new Argument<string>("name") { Description = "Team name" };
        var lead = new Option<string?>("--lead") { Description = "Lead agent of the team (must already exist)" };
        var command = f.Create("create", "Create a team", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var created = await api.CreateTeamAsync(project.Id,
                    new CreateTeamRequest { Name = ctx.Parse.GetValue(name)!, Lead = ctx.Parse.GetValue(lead) }, ct);
                ctx.Printer.Result(created, () => ctx.Printer.Line(
                    $"Team {created.Name} created (lead: {created.Lead ?? "—"}). Agents join with `team join <name> --role <role> --team {created.Name}`."));
            }
            return 0;
        });
        command.Add(name);
        command.Add(lead);
        return command;
    }
}

