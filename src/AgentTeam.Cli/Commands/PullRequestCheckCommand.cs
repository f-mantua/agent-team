using System.CommandLine;
using System.Text.Json.Nodes;
using AgentTeam.Cli.Output;
using AgentTeam.Cli.PullRequests;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>`team pr check`: reads the linked pull requests that are not merged with the user's `gh` and says what changed.</summary>
internal static class PullRequestCheckCommand
{
    public static Command Build(CommandFactory f) =>
        f.Create("check", "Read the linked pull requests on GitHub with your `gh` and release the tasks whose work was merged", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var check = new PullRequestCheck(api, project.Id, GitHubReader.Find(ctx.Env));
                var done = await check.RunAsync(state => state != PullRequestState.Merged, ct);
                if (done.Problem is { } problem)
                {
                    throw new CliException(ErrorCodes.GitHubCheckFailed, TextOf(problem) + " No task was changed.",
                        new JsonObject { ["problem"] = Printer.Lower(problem) });
                }
                ctx.Printer.Result(done.Changed, () => Print(ctx.Printer, done));
            }
            return 0;
        });

    /// <summary>Our own sentence: what `gh` printed is never shown.</summary>
    public static string TextOf(PullRequestCheckProblem problem) => problem switch
    {
        PullRequestCheckProblem.Unreachable => "GitHub could not be reached.",
        PullRequestCheckProblem.SignedOut => "Nobody is signed in to GitHub on this PC: run `gh auth login`.",
        PullRequestCheckProblem.GhMissing => "The program `gh` (GitHub CLI) was not found on PATH: install it and run `gh auth login`.",
        _ => "GitHub gave an unexpected answer.",
    };

    private static void Print(Printer printer, PullRequestCheckOutcome done)
    {
        if (done.Read == 0)
        {
            printer.Line("No pull request to check.");
            return;
        }
        var changed = done.Changed.PullRequests;
        printer.Line($"Checked {done.Read} pull request{(done.Read == 1 ? "" : "s")}{(changed.Count == 0 ? ": nothing changed" : "")}.");
        PullRequestCommands.PrintRows(printer, changed, "  ");
        if (done.Changed.Released.Count > 0)
        {
            printer.Line($"Released: {string.Join(", ", done.Changed.Released.Select(t => t.Number))}.");
        }
    }
}
