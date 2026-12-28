using System.CommandLine;
using System.Globalization;
using AgentTeam.Cli.Output;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>
/// 010: `team permission …`: the permission requests of the agents, answered by a lead or the human. The server decides
/// who may do what; here is only the wording.
/// </summary>
public static class PermissionCommands
{
    public static Command Build(CommandFactory f)
    {
        var permission = new Command("permission", "Permission requests of the agents: list them and answer them");
        permission.Add(List(f));
        permission.Add(Answer(f, "approve", "Approve a request (a lead of the agent's team, with a reason, or the human)", PermissionVerdict.Approve));
        permission.Add(Answer(f, "deny", "Deny a request (a lead of the agent's team, with a reason, or the human)", PermissionVerdict.Deny));
        permission.Add(Answer(f, "escalate", "Pass a request to the human (leads only, with a reason)", PermissionVerdict.Escalate));
        permission.Add(Answer(f, "block", "Block a lead's approval before the action runs (human only)", PermissionVerdict.Block));
        return permission;
    }

    private static Command List(CommandFactory f)
    {
        var all = new Option<bool>("--all") { Description = "Closed requests too" };
        var command = f.Create("list", "List the permission requests that concern you, newest first", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var everything = ctx.Parse.GetValue(all);
                var list = await api.PermissionsAsync(project.Id, open: !everything, ct);
                ctx.Printer.Result(list, () =>
                {
                    if (list.Count == 0)
                    {
                        ctx.Printer.Line(everything ? "No permission requests." : "No open permission requests.");
                    }
                    foreach (var p in list)
                    {
                        Print(ctx.Printer, p);
                    }
                });
            }
            return 0;
        });
        command.Add(all);
        return command;
    }

    private static Command Answer(CommandFactory f, string name, string description, PermissionVerdict verdict)
    {
        var id = new Argument<string>("id") { Description = "Request id" };
        var reason = new Option<string?>("--reason") { Description = "Why: the agent and the human read it (required from a lead)" };
        var command = f.Create(name, description, async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var p = await api.AnswerPermissionAsync(project.Id, ctx.Parse.GetValue(id)!, verdict, ctx.Parse.GetValue(reason), ct);
                ctx.Printer.Result(p, () => ctx.Printer.Line($"Request {p.Id}: {Outcome(p)}"));
            }
            return 0;
        });
        command.Add(id);
        command.Add(reason);
        return command;
    }

    private static string Outcome(PermissionDto p) => p.State switch
    {
        PermissionState.Undo => $"approved; the human can block it until {Time(p.UndoUntil)}, then it runs.",
        PermissionState.Human => "passed to the human.",
        PermissionState.Allowed => "allowed.",
        PermissionState.Denied => "denied.",
        PermissionState.Blocked => "blocked: the action will not run.",
        _ => $"{Printer.Lower(p.State)}.",
    };

    /// <summary>The request alone on its line and whole: it was written by the agent, and it is what gets approved.</summary>
    private static void Print(Printer printer, PermissionDto p)
    {
        var until = p.State switch
        {
            PermissionState.Lead => p.LeadUntil,
            PermissionState.Undo => p.UndoUntil,
            PermissionState.Human => p.HumanUntil,
            _ => null,
        };
        printer.Line($"{p.Id}  {p.Agent}  {Printer.Lower(p.State)}{(until is null ? "" : $" until {Time(until)}")}"
            + (p.Category is null ? "" : $"  [{Printer.OneLine(p.Category)}]"));
        printer.Line($"    request: {Printer.OneLine(p.Request)}");
        printer.Line($"    why: {Printer.OneLine(p.RouteReason)}" + (p.Task is null ? "" : $"  (task: {Printer.OneLine(p.Task)})"));
        foreach (var a in p.Answers)
        {
            printer.Line($"    {Time(a.At)} {a.By}: {Printer.Lower(a.Verdict)}" + (a.Reason is null ? "" : $": {Printer.OneLine(a.Reason)}"));
        }
    }

    private static string Time(DateTimeOffset? at) => at?.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture) ?? "—";
}
