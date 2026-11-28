using System.CommandLine;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>The `--web`, `--no-open` and `--revoke` options of `team board`.</summary>
public sealed class BoardWebOptions
{
    public Option<bool> Web { get; } = new("--web") { Description = "Open the live web board in the browser (human only)" };
    public Option<bool> NoOpen { get; } = new("--no-open") { Description = "With --web: only print the link" };
    public Option<bool> Revoke { get; } = new("--revoke") { Description = "With --web: revoke all board links of the project" };

    public void AddTo(Command command)
    {
        command.Add(Web);
        command.Add(NoOpen);
        command.Add(Revoke);
    }
}

/// <summary>`team board --web [--no-open]` and `team board --web --revoke` (contracts/cli.md, research R10).</summary>
public static class BoardWebCommand
{
    private const string RevokeHint = "Revoke all board links with `team board --web --revoke`.";

    /// <summary>Runs the web variant when --web is given; null when `team board` should show the text board.</summary>
    public static async Task<int?> RunAsync(CommandContext ctx, BoardWebOptions options, CancellationToken ct)
    {
        var revoke = ctx.Parse.GetValue(options.Revoke);
        var noOpen = ctx.Parse.GetValue(options.NoOpen);
        if (!ctx.Parse.GetValue(options.Web))
        {
            if (revoke || noOpen)
            {
                var option = revoke ? "--revoke" : "--no-open";
                throw new CliException(ErrorCodes.ValidationError, $"{option} is only valid with --web: `team board --web {option}`.");
            }
            return null;
        }
        var (api, project) = await ctx.AuthenticatedAsync(ct);
        using (api)
        {
            if (revoke)
            {
                await api.RevokeBoardAccessAsync(project.Id, ct);
                ctx.Printer.Result(new { revoked = true }, () => ctx.Printer.Line($"Revoked all board links of project {project.Name}."));
                return 0;
            }
            var access = await api.CreateBoardAccessAsync(project.Id, ct);
            var opened = !noOpen && TryOpen(ctx.Env, access.Url);
            ctx.Printer.Result(access, () =>
            {
                ctx.Printer.Line($"Board of project {project.Name}: {access.Url}");
                ctx.Printer.Line(opened ? "Opened in your browser. " + RevokeHint
                    : noOpen ? RevokeHint
                    : "Could not open the browser: open the link above manually. " + RevokeHint);
            });
            return 0;
        }
    }

    private static bool TryOpen(CliEnvironment env, string url)
    {
        try
        {
            return env.OpenBrowser(url);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Opening is best effort: the link is printed anyway.
            return false;
        }
    }
}
