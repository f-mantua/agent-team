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
        yield return f.Create("sessions", "List project sessions", async (ctx, ct) =>
        {
            ctx.RefuseInsideAgentSession("sessions","only the human manages sessions");
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var entries = await api.SessionsAsync(project.Id, ct);
                ctx.Printer.Result(entries, () =>
                {
                    foreach (var e in entries) ctx.Printer.Line($"{e.Id}  {e.Agent}  {e.Scope}  " +
                        (e.RevokedAt is { } at ? $"revoked {at:u}" : $"{e.ExpiresAt:u}"));
                });
            }
            return 0;
        });
        var id = new Argument<string>("id");
        var revoke = f.Create("revoke", "Revoke a device session", async (ctx, ct) =>
        {
            ctx.RefuseInsideAgentSession("revoke","only the human manages sessions");
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api) await api.RevokeAsync(project.Id,ctx.Parse.GetValue(id)!,ct);
            ctx.Printer.Result(new { revoked = true }, () => ctx.Printer.Line("Session revoked."));
            return 0;
        });
        revoke.Add(id);
        yield return revoke;
        var admin = new Option<bool>("--admin");
        var renew = f.Create("renew", "Rotate your current credential", async (ctx, ct) =>
        {
            RenewalDto result;
            if (ctx.Parse.GetValue(admin))
            {
                var imported = AgentTeam.Cli.Config.ComposeOwner.Read(ctx.Env.DataDirectory, new Uri(ctx.ServerUrl));
                using var owner = ctx.Administrator();
                result = await owner.RenewAsync(null,ct);
                if (imported != null) (imported with { Secret = result.Token }).Save(ctx.Env.DataDirectory);
                else
                {
                    var path = Path.Combine(ctx.Env.DataDirectory, "admin.token");
                    var temp = path + "." + Guid.NewGuid().ToString("N");
                    var settings = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
                    if (!OperatingSystem.IsWindows()) settings.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                    using (var output = new StreamWriter(temp,settings)) output.Write(result.Token);
                    File.Move(temp,path,true);
                }
            }
            else
            {
                var (api, project) = await ctx.AuthenticatedAsync(ct);
                using (api) result = await api.RenewAsync(project.Id,ct);
                ctx.Credentials.Save(project.Id,ctx.Agent,result.Token,ctx.ServerUrl);
            }
            ctx.Printer.Result(new { result.ExpiresAt }, () => ctx.Printer.Line($"Valid until {result.ExpiresAt:u}"));
            return 0;
        });
        renew.Add(admin);
        yield return renew;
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
                if (ctx.Agent == Config.Identity.Human)
                {
                    // Past expiry only the offline reset helps. The list does not say which human session is this one.
                    var now = ctx.Env.Time.GetUtcNow();
                    var ends = (await api.SessionsAsync(project.Id, ct))
                        .Where(s => s.Scope == "human" && s.RevokedAt == null && s.ExpiresAt > now)
                        .Select(s => (DateTimeOffset?)s.ExpiresAt).Min();
                    if (ends < now.AddDays(7))
                        ctx.Env.Error.WriteLine($"warning: a human credential of this project expires {ends:u}. Run `team renew` before then.");
                }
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
