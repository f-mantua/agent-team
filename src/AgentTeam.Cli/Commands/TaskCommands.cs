using System.CommandLine;
using System.Globalization;
using AgentTeam.Cli.Output;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>Task board: `team board` and `team task add/show/claim/assign/move/comment/comments/link/unlink/release`.</summary>
public static class TaskCommands
{
    public static IEnumerable<Command> Build(CommandFactory f)
    {
        yield return Board(f);
        var task = new Command("task", "Manage the board's tasks");
        task.Add(Add(f));
        task.Add(Show(f));
        task.Add(Claim(f));
        task.Add(Assign(f));
        task.Add(Move(f));
        task.Add(Comment(f));
        task.Add(Comments(f));
        foreach (var command in PullRequestCommands.ForTask(f))
        {
            task.Add(command);
        }
        yield return task;
    }

    private static Command Board(CommandFactory f)
    {
        var status = new Option<string?>("--status") { Description = "Only tasks in this status: todo, doing, review, done, blocked" };
        var mine = new Option<bool>("--mine") { Description = "Only tasks assigned to you" };
        var web = new BoardWebOptions();
        var command = f.Create("board", "Show the task board (--web: open the live board in the browser)", async (ctx, ct) =>
        {
            if (await BoardWebCommand.RunAsync(ctx, web, ct) is { } webExit)
            {
                return webExit;
            }
            var state = ctx.Parse.GetValue(status) is { } s ? Parsing.Enum<TaskState>(s, "--status") : (TaskState?)null;
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var tasks = await api.ListTasksAsync(project.Id, state, ctx.Parse.GetValue(mine), ct);
                ctx.Printer.Result(tasks, () =>
                {
                    if (tasks.Count == 0)
                    {
                        ctx.Printer.Line("No tasks.");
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
        web.AddTo(command);
        return command;
    }

    /// <summary>A board row; <paramref name="numbers"/> maps dependency ids to T-n numbers.</summary>
    public static string FormatRow(TaskDto t, IReadOnlyDictionary<string, string> numbers)
    {
        var extra = new List<string>();
        if (t.Team is not null)
        {
            extra.Add("team=" + t.Team);
        }
        if (t.DependsOn.Count > 0)
        {
            extra.Add("depends on " + string.Join(", ", t.DependsOn.Select(d => numbers.GetValueOrDefault(d, d))));
        }
        if (t.ReleasedAt is not null)
        {
            extra.Add("released");
        }
        return $"{t.Number,-6} {Printer.Lower(t.Status),-8} {t.Assignee ?? "—",-14} {Printer.OneLine(t.Title)}" + (extra.Count > 0 ? $"  ({string.Join("; ", extra)})" : "");
    }

    private static Command Add(CommandFactory f)
    {
        var title = new Argument<string>("title") { Description = "Task title" };
        var desc = new Option<string?>("--desc") { Description = "Description" };
        var assign = new Option<string?>("--assign") { Description = "Assignee (receives a task message)" };
        var team = new Option<string?>("--team") { Description = "The task's team" };
        var depends = new Option<string[]>("--depends") { Description = "Task it depends on (e.g. T-3), repeatable" };
        var command = f.Create("add", "Create a task", async (ctx, ct) =>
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
                ctx.Printer.Result(task, () => ctx.Printer.Line($"Created {task.Number}: {Printer.OneLine(task.Title)}" + (task.Assignee is null ? "" : $" (assigned to {task.Assignee})")));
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
        var command = f.Create("show", "Show a task with its history", async (ctx, ct) =>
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
                    ctx.Printer.Line($"{t.Number}  {Printer.OneLine(t.Title)}");
                    var released = t.ReleasedAt is { } at ? ", released " + LocalTime(at) : "";
                    ctx.Printer.Line($"  status: {Printer.Lower(t.Status)}{released}  assigned to: {t.Assignee ?? "—"}  team: {t.Team ?? "—"}  created by: {t.CreatedBy}  version: {t.Version}");
                    if (dependencies.Count > 0)
                    {
                        ctx.Printer.Line($"  depends on: {string.Join(", ", dependencies)}");
                    }
                    if (t.Refs.Count > 0)
                    {
                        ctx.Printer.Line($"  refs: {string.Join(" · ", t.Refs.Select(Printer.FormatRef))}");
                    }
                    PullRequestCommands.PrintOf(ctx.Printer, t);
                    if (t.Description.Length > 0)
                    {
                        ctx.Printer.Line();
                        // T-16: every line indented, so no description line can look like a message header.
                        ctx.Printer.Line(Printer.Indented(t.Description));
                    }
                    if (t.History is { Count: > 0 } history)
                    {
                        ctx.Printer.Line();
                        ctx.Printer.Line("History:");
                        foreach (var e in history)
                        {
                            var from = e.FromStatus is { } s ? Printer.Lower(s) + " → " : "";
                            ctx.Printer.Line($"  {LocalTime(e.At)}  {e.Actor,-12} {from}{Printer.Lower(e.ToStatus)}"
                                + (e.Assignee is null ? "" : $"  assigned to {e.Assignee}")
                                + (e.Reason is null ? "" : $"  reason: {Printer.OneLine(e.Reason)}"));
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
        var command = f.Create("claim", "Claim an unassigned task (it becomes doing)", async (ctx, ct) =>
            await UpdateAsync(ctx, ct, (api, pid, c) => api.ClaimTaskAsync(pid, ctx.Parse.GetValue(id)!, c),
                t => $"{t.Number} claimed by {t.Assignee}: now {Printer.Lower(t.Status)}."));
        command.Add(id);
        return command;
    }

    private static Command Assign(CommandFactory f)
    {
        var id = TaskArgument();
        var agent = new Argument<string>("agent") { Description = "New assignee" };
        var command = f.Create("assign", "Assign a task to an agent", async (ctx, ct) =>
            await UpdateAsync(ctx, ct, (api, pid, c) => api.AssignTaskAsync(pid, ctx.Parse.GetValue(id)!, ctx.Parse.GetValue(agent)!, c),
                t => $"{t.Number} assigned to {t.Assignee}."));
        command.Add(id);
        command.Add(agent);
        return command;
    }

    private static Command Move(CommandFactory f)
    {
        var id = TaskArgument();
        var status = new Argument<string>("status") { Description = "todo, doing, review, done, blocked" };
        var reason = new Option<string?>("--reason") { Description = "Reason (required for blocked)" };
        var command = f.Create("move", "Change a task's status", async (ctx, ct) =>
        {
            var state = Parsing.Enum<TaskState>(ctx.Parse.GetValue(status)!, "status");
            return await UpdateAsync(ctx, ct,
                (api, pid, c) => api.MoveTaskAsync(pid, ctx.Parse.GetValue(id)!, new UpdateTaskStatusRequest { Status = state, Reason = ctx.Parse.GetValue(reason) }, c),
                t => $"{t.Number} is now {Printer.Lower(t.Status)}.");
        });
        command.Add(id);
        command.Add(status);
        command.Add(reason);
        return command;
    }

    private static Command Comment(CommandFactory f)
    {
        var id = TaskArgument();
        var text = new Argument<string>("text") { Description = "Comment text" };
        var command = f.Create("comment", "Comment on a task (notifies the people involved)", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var c = await api.AddCommentAsync(project.Id, ctx.Parse.GetValue(id)!, ctx.Parse.GetValue(text)!, ct);
                ctx.Printer.Result(c, () => ctx.Printer.Line(c.Recipients.Count == 0
                    ? $"Comment on {c.TaskNumber} saved."
                    : $"Comment on {c.TaskNumber} sent to {string.Join(", ", c.Recipients.Select(NameOf))}."));
            }
            return 0;
        });
        command.Add(id);
        command.Add(text);
        return command;
    }

    private static Command Comments(CommandFactory f)
    {
        var id = TaskArgument();
        var command = f.Create("comments", "List a task's comments", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var comments = await api.ListCommentsAsync(project.Id, ctx.Parse.GetValue(id)!, ct);
                ctx.Printer.Result(comments, () =>
                {
                    if (comments.Count == 0)
                    {
                        ctx.Printer.Line("No comments.");
                    }
                    foreach (var c in comments)
                    {
                        var at = c.CreatedAt.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
                        // T-16: continuation lines indented, so no comment line can look like a message header.
                        ctx.Printer.Line($"[{at}] {c.Author}: {Printer.Indented(c.Body, skip: 1)}");
                    }
                });
            }
            return 0;
        });
        command.Add(id);
        return command;
    }

    /// <summary>"dev-1@default" → "dev-1", "human" → "human" (Core address parser; an unparsable value as it is).</summary>
    private static string NameOf(string address) =>
        Core.Domain.Address.TryParse(address, out var a) ? a.Name ?? a.ToString() : address;

    internal static string LocalTime(DateTimeOffset at) =>
        at.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static Argument<string> TaskArgument() => new("task") { Description = "Task number (e.g. T-3) or id" };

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
