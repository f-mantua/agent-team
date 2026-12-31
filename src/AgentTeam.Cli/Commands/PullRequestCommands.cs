using System.CommandLine;
using AgentTeam.Cli.Client;
using AgentTeam.Cli.Output;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>Pull requests on tasks: `team task link|unlink|release`, `team pr list` and their part of `team task show`.</summary>
internal static class PullRequestCommands
{
    public static Command Build(CommandFactory f)
    {
        var command = new Command("pr", "Pull requests linked to tasks");
        command.Add(f.Create("list", "List the linked pull requests: first the ones waiting for a merge", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var list = await api.ListPullRequestsAsync(project.Id, ct);
                ctx.Printer.Result(list, () => Print(ctx.Printer, list));
            }
            return 0;
        }));
        command.Add(PullRequestCheckCommand.Build(f));
        return command;
    }

    /// <summary>`link`, `unlink` and `release`, for the command `team task`.</summary>
    public static IEnumerable<Command> ForTask(CommandFactory f)
    {
        yield return Change(f, "link", "Link a pull request to the tasks it delivers", PullRequestClient.LinkPullRequestAsync);
        yield return Change(f, "unlink", "Remove a pull request from tasks", PullRequestClient.UnlinkPullRequestAsync);
        yield return Release(f);
    }

    private static Command Release(CommandFactory f)
    {
        var tasks = TasksArgument();
        var command = f.Create("release", "Mark tasks in done as Released: their work is on the main branch", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var released = await api.ReleaseTasksAsync(project.Id, ctx.Parse.GetValue(tasks)!, ct);
                ctx.Printer.Result(released, () => ctx.Printer.Line($"Released: {string.Join(", ", released.Select(t => t.Number))}."));
            }
            return 0;
        });
        command.Add(tasks);
        return command;
    }

    private static Argument<string[]> TasksArgument() =>
        new("tasks") { Description = "Task numbers (e.g. T-3 T-4) or ids", Arity = ArgumentArity.OneOrMore };

    private static Command Change(CommandFactory f, string name, string description,
        Func<TeamApiClient, string, PullRequestLinkRequest, CancellationToken, Task<LinkedPullRequestDto>> call)
    {
        var url = new Argument<string>("url") { Description = "Address of the pull request" };
        var tasks = TasksArgument();
        var command = f.Create(name, description, async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var request = new PullRequestLinkRequest { Url = ctx.Parse.GetValue(url)!, Tasks = ctx.Parse.GetValue(tasks)! };
                var pr = await call(api, project.Id, request, ct);
                ctx.Printer.Result(pr, () => ctx.Printer.Line($"{Printer.OneLine(pr.Url)} is "
                    + (pr.Tasks.Count == 0 ? "not linked to any task." : $"linked to {string.Join(", ", pr.Tasks.Select(t => t.Number))}.")));
            }
            return 0;
        });
        command.Add(url);
        command.Add(tasks);
        return command;
    }

    /// <summary>The pull requests of a task in `team task show`; nothing for a task without any.</summary>
    public static void PrintOf(Printer printer, TaskDto task)
    {
        if (task.PullRequests is not { Count: > 0 } pullRequests)
        {
            return;
        }
        var waits = task.MergeStatus is { } status ? $" ({TextOf(status)})" : "";
        printer.Line($"  pull requests{waits}:");
        PrintRows(printer, pullRequests, "    ");
    }

    /// <summary>One line for each: its state and address.</summary>
    public static void PrintRows(Printer printer, IReadOnlyList<PullRequestDto> pullRequests, string indent)
    {
        var width = pullRequests.Count == 0 ? 0 : WidthOf(pullRequests);
        foreach (var pr in pullRequests)
        {
            printer.Line(indent + Row(pr, width));
        }
    }

    private static void Print(Printer printer, PullRequestListDto list)
    {
        if (list.PullRequests.Count == 0)
        {
            printer.Line("No pull requests.");
            return;
        }
        var width = WidthOf(list.PullRequests);
        foreach (var group in list.PullRequests.GroupBy(GroupOf).OrderBy(g => g.Key))
        {
            printer.Line(group.Key switch { Group.Waiting => "Waiting for a merge:", Group.NeedsYou => "Needs you:", _ => "Others:" });
            foreach (var pr in group)
            {
                printer.Line("  " + Row(pr, width));
                foreach (var t in pr.Tasks)
                {
                    var note = t.ReleasedAt is not null ? "  (released)"
                        : t.MergeStatus == MergeStatus.MergedNotReleased ? $"  ({TextOf(MergeStatus.MergedNotReleased)})" : "";
                    printer.Line($"    {t.Number,-6} {Printer.Lower(t.Status),-8} {Printer.OneLine(t.Title)}{note}");
                }
            }
        }
        PrintAge(printer, list.Check);
    }

    private static void PrintAge(Printer printer, PullRequestCheckDto check)
    {
        const string old = ": these states may not be up to date.";
        if (check.LastSuccessAt is { } at)
        {
            printer.Line($"Checked {TaskCommands.LocalTime(at)}" + (check.UpToDate ? "." : old));
        }
        else if (!check.UpToDate)
        {
            printer.Line("Never checked" + old);
        }
        if (check.LastProblem is { } problem)
        {
            printer.Line("The last check failed: " + PullRequestCheckCommand.TextOf(problem));
        }
    }

    /// <summary>The parts of `team pr list`, in the order they are printed.</summary>
    private enum Group { Waiting, NeedsYou, Other }

    private static Group GroupOf(LinkedPullRequestDto pr)
    {
        bool Any(MergeStatus status) => pr.Tasks.Any(t => t.MergeStatus == status);
        if (Any(MergeStatus.WaitingForMerge))
        {
            return Group.Waiting;
        }
        var failed = pr.State == PullRequestState.Closed || pr.Problem is not null;
        return Any(MergeStatus.MergedNotReleased) || (failed && Any(MergeStatus.NeedsHuman)) ? Group.NeedsYou : Group.Other;
    }

    private static int WidthOf(IEnumerable<PullRequestDto> pullRequests) => pullRequests.Max(p => TextOf(p).Length);

    private static string Row(PullRequestDto pr, int width) => $"{TextOf(pr).PadRight(width)}  {Printer.OneLine(pr.Url)}";

    private static string TextOf(PullRequestDto pr) => pr switch
    {
        { Problem: not null } => "could not be checked",
        { Repository: null } => "not checked automatically",
        { State: PullRequestState.Unchecked } => "not checked yet",
        { State: PullRequestState.Closed } => "closed without a merge",
        _ => Printer.Lower(pr.State),
    };

    private static string TextOf(MergeStatus status) => status switch
    {
        MergeStatus.WaitingForMerge => "waiting for a merge",
        MergeStatus.MergedNotReleased => "PR merged, task not released",
        _ => "needs you: a PR was closed without a merge or could not be checked",
    };
}
