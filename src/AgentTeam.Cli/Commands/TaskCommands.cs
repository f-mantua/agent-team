using System.CommandLine;
using System.Globalization;
using AgentTeam.Cli.Output;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>Task board: `team board` e `team task add/show/claim/assign/move`.</summary>
public static class TaskCommands
{
    public static IEnumerable<Command> Build(CommandFactory f)
    {
        yield return Board(f);
        var task = new Command("task", "Gestione dei task della board");
        task.Add(Add(f));
        task.Add(Show(f));
        task.Add(Claim(f));
        task.Add(Assign(f));
        task.Add(Move(f));
        yield return task;
    }

    private static Command Board(CommandFactory f)
    {
        var status = new Option<string?>("--status") { Description = "Solo task in questo stato: todo, doing, review, done, blocked" };
        var mine = new Option<bool>("--mine") { Description = "Solo i task assegnati a te" };
        var command = f.Create("board", "Mostra la board dei task", async (ctx, ct) =>
        {
            var state = ctx.Parse.GetValue(status) is { } s ? Parsing.Enum<TaskState>(s, "--status") : (TaskState?)null;
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var tasks = await api.ListTasksAsync(project.Id, state, ctx.Parse.GetValue(mine), ct);
                ctx.Printer.Result(tasks, () =>
                {
                    if (tasks.Count == 0)
                    {
                        ctx.Printer.Line("Nessun task.");
                    }
                    var numbers = tasks.ToDictionary(t => t.Id, t => t.Number);
                    foreach (var t in tasks)
                    {
                        ctx.Printer.Line(FormatRow(t, numbers));
                    }
                });
            }
            return 0;
        });
        command.Add(status);
        command.Add(mine);
        return command;
    }

    /// <summary>Riga della board; <paramref name="numbers"/> traduce gli id delle dipendenze in numeri T-n.</summary>
    public static string FormatRow(TaskDto t, IReadOnlyDictionary<string, string> numbers)
    {
        var extra = new List<string>();
        if (t.Team is not null)
        {
            extra.Add("team=" + t.Team);
        }
        if (t.DependsOn.Count > 0)
        {
            extra.Add("dipende da " + string.Join(", ", t.DependsOn.Select(d => numbers.GetValueOrDefault(d, d))));
        }
        return $"{t.Number,-6} {Printer.Lower(t.Status),-8} {t.Assignee ?? "—",-14} {t.Title}" + (extra.Count > 0 ? $"  ({string.Join("; ", extra)})" : "");
    }

    private static Command Add(CommandFactory f)
    {
        var title = new Argument<string>("titolo") { Description = "Titolo del task" };
        var desc = new Option<string?>("--desc") { Description = "Descrizione" };
        var assign = new Option<string?>("--assign") { Description = "Assegnatario (riceve un messaggio task)" };
        var team = new Option<string?>("--team") { Description = "Team del task" };
        var depends = new Option<string[]>("--depends") { Description = "Task da cui dipende (es. T-3), ripetibile" };
        var command = f.Create("add", "Crea un task", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var task = await api.CreateTaskAsync(project.Id, new CreateTaskRequest
                {
                    Title = ctx.Parse.GetValue(title)!,
                    Description = ctx.Parse.GetValue(desc),
                    Assignee = ctx.Parse.GetValue(assign),
                    Team = ctx.Parse.GetValue(team),
                    DependsOn = ctx.Parse.GetValue(depends) is { Length: > 0 } d ? d : null,
                }, ct);
                ctx.Printer.Result(task, () => ctx.Printer.Line($"Creato {task.Number}: {task.Title}" + (task.Assignee is null ? "" : $" (assegnato a {task.Assignee})")));
            }
            return 0;
        });
        command.Add(title);
        command.Add(desc);
        command.Add(assign);
        command.Add(team);
        command.Add(depends);
        return command;
    }

    private static Command Show(CommandFactory f)
    {
        var id = TaskArgument();
        var command = f.Create("show", "Mostra un task con il suo storico", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var t = await api.GetTaskAsync(project.Id, ctx.Parse.GetValue(id)!, ct);
                var dependencies = new List<string>();
                if (!ctx.Printer.IsJson)
                {
                    foreach (var d in t.DependsOn)
                    {
                        dependencies.Add((await api.GetTaskAsync(project.Id, d, ct)).Number);
                    }
                }
                ctx.Printer.Result(t, () =>
                {
                    ctx.Printer.Line($"{t.Number}  {t.Title}");
                    ctx.Printer.Line($"  stato: {Printer.Lower(t.Status)}  assegnato a: {t.Assignee ?? "—"}  team: {t.Team ?? "—"}  creato da: {t.CreatedBy}  versione: {t.Version}");
                    if (dependencies.Count > 0)
                    {
                        ctx.Printer.Line($"  dipende da: {string.Join(", ", dependencies)}");
                    }
                    if (t.Refs.Count > 0)
                    {
                        ctx.Printer.Line($"  refs: {string.Join(" · ", t.Refs.Select(Printer.FormatRef))}");
                    }
                    if (t.Description.Length > 0)
                    {
                        ctx.Printer.Line();
                        ctx.Printer.Line(t.Description);
                    }
                    if (t.History is { Count: > 0 } history)
                    {
                        ctx.Printer.Line();
                        ctx.Printer.Line("Storico:");
                        foreach (var e in history)
                        {
                            var from = e.FromStatus is { } s ? Printer.Lower(s) + " → " : "";
                            var at = e.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                            ctx.Printer.Line($"  {at}  {e.Actor,-12} {from}{Printer.Lower(e.ToStatus)}"
                                + (e.Assignee is null ? "" : $"  assegnato a {e.Assignee}")
                                + (e.Reason is null ? "" : $"  motivo: {e.Reason}"));
                        }
                    }
                });
            }
            return 0;
        });
        command.Add(id);
        return command;
    }

    private static Command Claim(CommandFactory f)
    {
        var id = TaskArgument();
        var command = f.Create("claim", "Prendi in carico un task libero (diventa doing)", async (ctx, ct) =>
            await UpdateAsync(ctx, ct, (api, pid, c) => api.ClaimTaskAsync(pid, ctx.Parse.GetValue(id)!, c),
                t => $"{t.Number} preso in carico da {t.Assignee}: ora è {Printer.Lower(t.Status)}."));
        command.Add(id);
        return command;
    }

    private static Command Assign(CommandFactory f)
    {
        var id = TaskArgument();
        var agent = new Argument<string>("agente") { Description = "Nuovo assegnatario" };
        var command = f.Create("assign", "Assegna un task a un agente", async (ctx, ct) =>
            await UpdateAsync(ctx, ct, (api, pid, c) => api.AssignTaskAsync(pid, ctx.Parse.GetValue(id)!, ctx.Parse.GetValue(agent)!, c),
                t => $"{t.Number} assegnato a {t.Assignee}."));
        command.Add(id);
        command.Add(agent);
        return command;
    }

    private static Command Move(CommandFactory f)
    {
        var id = TaskArgument();
        var status = new Argument<string>("status") { Description = "todo, doing, review, done, blocked" };
        var reason = new Option<string?>("--reason") { Description = "Motivo (obbligatorio per blocked)" };
        var command = f.Create("move", "Cambia lo stato di un task", async (ctx, ct) =>
        {
            var state = Parsing.Enum<TaskState>(ctx.Parse.GetValue(status)!, "status");
            return await UpdateAsync(ctx, ct,
                (api, pid, c) => api.MoveTaskAsync(pid, ctx.Parse.GetValue(id)!, new UpdateTaskStatusRequest { Status = state, Reason = ctx.Parse.GetValue(reason) }, c),
                t => $"{t.Number} ora è {Printer.Lower(t.Status)}.");
        });
        command.Add(id);
        command.Add(status);
        command.Add(reason);
        return command;
    }

    private static Argument<string> TaskArgument() => new("task") { Description = "Numero del task (es. T-3) o id" };

    private static async Task<int> UpdateAsync(CommandContext ctx, CancellationToken ct,
        Func<Client.TeamApiClient, string, CancellationToken, Task<TaskDto>> call, Func<TaskDto, string> describe)
    {
        var (api, project) = await ctx.AuthenticatedAsync(ct);
        using (api)
        {
            var task = await call(api, project.Id, ct);
            ctx.Printer.Result(task, () => ctx.Printer.Line(describe(task)));
        }
        return 0;
    }
}
