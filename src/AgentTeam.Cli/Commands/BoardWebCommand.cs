using System.CommandLine;
using AgentTeam.Cli.Client;
using AgentTeam.Cli.Config;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>The `--web`, `--no-open` and `--revoke` options of `team board`.</summary>
public sealed class BoardWebOptions
{
    public Option<bool> Write { get; } = new("--write") { Description = "Allow task updates, comments, messages, urgent directives and answers to questions between agents for eight hours" };
    public Option<bool> Qr { get; } = new("--qr") { Description = "Print a private single-project QR code (HTTPS only)" };
    public Option<bool> Web { get; } = new("--web") { Description = "Open the live web board in the browser (human only)" };
    public Option<bool> NoOpen { get; } = new("--no-open") { Description = "With --web: only print the link" };
    public Option<bool> Revoke { get; } = new("--revoke") { Description = "With --web: revoke all board links of the project" };

    public Option<bool> Answer { get; } = new("--answer") { Description = "With --web: also create an answer link (answer questions from the web board)" };
    public Option<int?> AnswerHours { get; } = new("--answer-hours") { Description = "With --answer: hours the answer link is valid, 1-168 (default 8)" };

    public void AddTo(Command command)
    {
        command.Add(Web);
        command.Add(Qr);
        command.Add(Write);
        command.Add(NoOpen);
        command.Add(Revoke);
        command.Add(Answer);
        command.Add(AnswerHours);
    }
}

internal static class WebBoardLimits
{
    public const int MaxAnswerHours = 168;
}

/// <summary>`team board --web [--no-open]` and `team board --web --revoke` (contracts/cli.md, research R10).</summary>
public static class BoardWebCommand
{
    private const string RevokeHint = "Revoke all board links with `team board --web --revoke`.";

    /// <summary>Runs the web variant when --web is given; null when `team board` should show the text board.</summary>
    public static async Task<int?> RunAsync(CommandContext ctx, BoardWebOptions options, CancellationToken ct)
    {
        var write = ctx.Parse.GetValue(options.Write);
        if (write && (!ctx.Parse.GetValue(options.Web) || ctx.Parse.GetValue(options.Revoke)))
            throw new CliException(ErrorCodes.ValidationError, "--write requires --web without --revoke.");
        var qr = ctx.Parse.GetValue(options.Qr);
        var revoke = ctx.Parse.GetValue(options.Revoke);
        var noOpen = ctx.Parse.GetValue(options.NoOpen);
        var answer = ctx.Parse.GetValue(options.Answer);
        var answerHours = ctx.Parse.GetValue(options.AnswerHours);
        if (qr && (!ctx.Parse.GetValue(options.Web) || revoke || new Uri(ctx.ServerUrl).Scheme != Uri.UriSchemeHttps))
            throw new CliException(ErrorCodes.ValidationError, "--qr requires --web and an HTTPS origin without --revoke.");
        if (!ctx.Parse.GetValue(options.Web))
        {
            if (revoke || noOpen || answer || answerHours is not null)
            {
                var option = revoke ? "--revoke" : noOpen ? "--no-open" : answer ? "--answer" : "--answer-hours";
                throw new CliException(ErrorCodes.ValidationError, $"{option} is only valid with --web: `team board --web {option}`.");
            }
            return null;
        }
        if (answerHours is not null && !answer)
        {
            throw new CliException(ErrorCodes.ValidationError, "--answer-hours is only valid with --answer: `team board --web --answer --answer-hours N`.");
        }
        if (answerHours is < 1 or > WebBoardLimits.MaxAnswerHours)
        {
            throw new CliException(ErrorCodes.ValidationError, $"--answer-hours must be between 1 and {WebBoardLimits.MaxAnswerHours}.");
        }
        // HOTFIX-005: a board link gives the human's view of the project.
        ctx.RefuseInsideAgentSession("board --web", "only the human opens or revokes board links");
        var (api, project) = await ctx.AuthenticatedAsync(ct);
        using (api)
        {
            if (revoke)
            {
                await api.RevokeBoardAccessAsync(project.Id, ct);
                ctx.Printer.Result(new { revoked = true },
                    () => ctx.Printer.Line($"Revoked all board links and answer links of project {project.Name}."));
                return 0;
            }
            var access = await api.CreateBoardAccessAsync(project.Id, ct,
                answer || write ? new BoardAccessRequest { Write = write, Answer = answer, AnswerHours = answerHours } : null);
            if (qr && !IsSafeToOpen(access.Url, ctx.ServerUrl, project.Id))
                throw new CliException(ErrorCodes.ValidationError, "Unexpected board URL.");
            var (others, elsewhere) = qr
                ? (new List<(string ProjectId, string Token)>(), 0)
                : await SwitcherTokensAsync(ctx, project.Id, ct);
            if (others.Count > 0)
            {
                // contracts/board-switcher.md: #token=<current>&p=<pid>.<token>,… (ids and tokens are url-safe).
                access = access with { Url = $"{access.Url}&p={string.Join(',', others.Select(o => $"{o.ProjectId}.{o.Token}"))}" };
            }
            ctx.Printer.Result(access, () =>
            {
                if (access.WriteExpiresAt is { } writeExpiry)
                    ctx.Printer.Line($"Write access valid until {writeExpiry.ToLocalTime():yyyy-MM-dd HH:mm}.");
                if (access.ReadExpiresAt is { } expiry)
                    ctx.Printer.Line($"Read access valid until {expiry.ToLocalTime():yyyy-MM-dd HH:mm}.");
                if (access.AnswerExpiresAt is { } until)
                {
                    ctx.Printer.Line($"Answer link valid until {until.ToLocalTime():yyyy-MM-dd HH:mm} (revoke: team board --web --revoke).");
                }
                var opened = !noOpen && IsSafeToOpen(access.Url, ctx.ServerUrl, project.Id) && TryOpen(ctx.Env, access.Url);
                ctx.Printer.Line($"Board of project {project.Name}: {access.Url}");
                if (qr)
                {
                    using var code = QRCoder.QRCodeGenerator.GenerateQrCode(access.Url, QRCoder.QRCodeGenerator.ECCLevel.M);
                    ctx.Printer.Line($"QR requires {code.ModuleMatrix.Count * 2} columns. Widen your terminal before scanning to avoid wrapping.");
                    foreach (var row in code.ModuleMatrix)
                        ctx.Printer.Line(string.Concat(row.Cast<bool>().Select(bit => bit ? "██" : "  ")));
                }
                if (elsewhere > 0)
                {
                    ctx.Printer.Line($"Switcher: {others.Count} projects ({elsewhere} on other servers not included).");
                }
                ctx.Printer.Line(opened ? "Opened in your browser. " + RevokeHint
                    : noOpen ? RevokeHint
                    : "Could not open the browser: open the link above manually. " + RevokeHint);
            });
            return 0;
        }
    }

    /// <summary>
    /// T055: a new board token for every other known project (<see cref="KnownProjects.List"/>: those human holds a token
    /// for) on the same origin as the current one, plus how many are on other servers. A project whose token cannot be
    /// made (gone, revoked, server refuses) is left out; it is not an error of the command.
    /// </summary>
    private static async Task<(List<(string ProjectId, string Token)> Others, int Elsewhere)> SwitcherTokensAsync(
        CommandContext ctx, string currentProjectId, CancellationToken ct)
    {
        var others = new List<(string, string)>();
        var elsewhere = 0;
        IReadOnlyList<KnownProject> known;
        try
        {
            known = new KnownProjects(ctx.Env.DataDirectory, ctx.Env.Time).List();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CliException or System.Text.Json.JsonException)
        {
            return (others, 0); // an unreadable projects.json only means no switcher
        }
        foreach (var other in known.Where(p => p.ProjectId != currentProjectId))
        {
            if (!SameOrigin(other.Server, ctx.ServerUrl))
            {
                elsewhere++;
                continue;
            }
            if (ctx.Credentials.Get(other.ProjectId, Identity.Human, ctx.ServerUrl) is not { } token)
            {
                continue;
            }
            try
            {
                using var otherApi = TeamApiClient.Create(ctx.Env, ctx.ServerUrl, token);
                others.Add((other.ProjectId, (await otherApi.CreateBoardAccessAsync(other.ProjectId, ct)).Token));
            }
            catch (CliException)
            {
            }
        }
        return (others, elsewhere);
    }

    private static bool SameOrigin(string a, string b) =>
        Uri.TryCreate(a, UriKind.Absolute, out var left) && Uri.TryCreate(b, UriKind.Absolute, out var right)
        && string.Equals(left.GetLeftPart(UriPartial.Authority), right.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Only a link to this project's board page on the server we talk to is handed to the system's opener (which on
    /// Windows goes through cmd): http(s), same origin as the server, no whitespace or control characters.
    /// </summary>
    public static bool IsSafeToOpen(string url, string serverUrl, string projectId) =>
        Uri.TryCreate(url, UriKind.Absolute, out var link)
        && Uri.TryCreate(serverUrl, UriKind.Absolute, out var server)
        && link.Scheme is "http" or "https"
        && string.Equals(link.GetLeftPart(UriPartial.Authority), server.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase)
        && link.AbsolutePath == $"/board/{projectId}"
        && !url.Any(c => char.IsWhiteSpace(c) || char.IsControl(c));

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
