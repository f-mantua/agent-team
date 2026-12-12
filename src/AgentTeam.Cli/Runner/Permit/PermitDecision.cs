using System.Globalization;
using System.Text;
using AgentTeam.Cli.Client;
using AgentTeam.Cli.Config;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Runner.Permit;

/// <summary>What an agent's CLI wants to do: tool, its arguments on one line, and the folder it runs in.</summary>
public sealed record PermitRequest(string Tool, string Arguments, string Cwd);

/// <summary>The decision: allowed, or denied with a reason for the agent; the question it came from.</summary>
public sealed record PermitVerdict(bool Allowed, string? Message, string? QuestionId)
{
    /// <summary>
    /// Best-effort work for once the verdict has been given to the CLI (the expired notice to human, at most 5 s):
    /// it never delays the verdict (PR #14 second review). Null when there is nothing to do.
    /// </summary>
    public Func<Task>? AfterReply { get; init; }
}

/// <summary>A question waiting for the human (`permission.json`).</summary>
public sealed record PendingQuestion(string QuestionId, string Tool, DateTimeOffset Since);

/// <summary>Where permit leaves its traces in the runner folder: `permission.json` and the runner log.</summary>
public interface IPermitJournal
{
    /// <summary>A question is waiting for the human (write `permission.json`).</summary>
    void QuestionPending(PendingQuestion pending);

    /// <summary>No question is waiting any more (delete `permission.json`).</summary>
    void QuestionClosed();

    /// <summary>A runner log event: <c>{"kind":"runner","event":name,...fields}</c>.</summary>
    void Log(string name, IReadOnlyDictionary<string, string?> fields);
}

/// <summary>A journal that records nothing: permit run outside a runner (no AGENT_TEAM_RUNNER_DIR).</summary>
public sealed class NoJournal : IPermitJournal
{
    public static NoJournal Instance { get; } = new();

    public void QuestionPending(PendingQuestion pending)
    {
    }

    public void QuestionClosed()
    {
    }

    public void Log(string name, IReadOnlyDictionary<string, string?> fields)
    {
    }
}

/// <summary>
/// The decision procedure shared by `permit --mcp` and `permit --copilot-hook` (contracts/permit.md): a question to
/// `human` in thread `perm-&lt;agent&gt;`, then the first answer FROM human decides; no answer in time denies.
/// </summary>
public sealed class PermitDecision(
    TeamApiClient api, string projectId, AgentSpec agent, IPermitJournal journal, TimeProvider time, TimeSpan poll)
{
    /// <summary>Longest arguments text shown to the human.</summary>
    public const int MaxArguments = 500;

    /// <summary>Longest tool name shown to the human.</summary>
    public const int MaxTool = 100;

    static readonly HashSet<string> YesWords = new(StringComparer.Ordinal) { "yes", "y", "si", "sì", "allow", "ok" };

    /// <summary>How long the expired notice may take, after the verdict was given.</summary>
    public static readonly TimeSpan NoticeLimit = TimeSpan.FromSeconds(5);

    public async Task<PermitVerdict> DecideAsync(PermitRequest request, CancellationToken ct)
    {
        // Every call, polling included, ends at the deadline (PR #14 second review): a stalled response must not hold
        // the deny past permissionTimeoutMinutes. Monotonic: the TimeProvider's clock, not the wall clock.
        var timeout = TimeSpan.FromMinutes(agent.PermissionTimeoutMinutes);
        var start = time.GetTimestamp();
        using var deadline = new CancellationTokenSource(timeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
        MessageDto question;
        try
        {
            question = await api.SendAsync(projectId, new SendMessageRequest
        {
            To = [Identity.Human],
            Type = MessageType.Question,
            Thread = $"perm-{agent.Name}",
            // The human approves what they read: every part from the agent's CLI is quoted on one line, with what it
            // really holds visible (line breaks, tabs, bidi overrides as escapes; spaces kept), cuts marked (PR #14).
            Body = $"Permission request from {agent.Name} ({agent.Cli}): tool {Quote(request.Tool, MaxTool)}, " +
                   $"arguments {Quote(request.Arguments, MaxArguments)}, in {Quote(request.Cwd, MaxArguments)}. Answer yes or no.",
            }, linked.Token);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            return TimedOut(null).Verdict;
        }
        journal.QuestionPending(new PendingQuestion(question.Id, request.Tool, time.GetUtcNow()));
        try
        {
            var verdict = await WaitForHumanAsync(question, start, timeout, deadline, linked.Token, ct);
            journal.Log("permission", new Dictionary<string, string?>
            {
                ["questionId"] = question.Id,
                ["verdict"] = verdict.Allowed ? "allow" : "deny",
                ["by"] = verdict.By,
            });
            return verdict.By == "timeout"
                ? verdict.Verdict with { AfterReply = () => NoticeAsync(question.Id) }
                : verdict.Verdict;
        }
        finally
        {
            journal.QuestionClosed();
        }
    }

    /// <summary>
    /// Closes a permission question nobody answered (contracts/permit.md): a status to human in its thread, so it does
    /// not stay open in their inbox. Best effort: the verdict is already deny.
    /// </summary>
    public static async Task ExpiredAsync(TeamApiClient api, string projectId, string agent, string questionId, CancellationToken ct)
    {
        try
        {
            await api.SendAsync(projectId, new SendMessageRequest
            {
                To = [Identity.Human],
                Type = MessageType.Status,
                Thread = $"perm-{agent}",
                ReplyTo = questionId,
                Body = $"permission question {questionId} expired: denied",
            }, ct);
        }
        catch (CliException)
        {
        }
    }

    /// <summary>The expired notice, bounded by <see cref="NoticeLimit"/>; never throws.</summary>
    async Task NoticeAsync(string questionId)
    {
        using var bound = new CancellationTokenSource(NoticeLimit, time);
        try
        {
            await ExpiredAsync(api, projectId, agent.Name, questionId, bound.Token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    (PermitVerdict Verdict, bool Allowed, string By) TimedOut(string? questionId)
    {
        var minutes = agent.PermissionTimeoutMinutes.ToString(CultureInfo.InvariantCulture);
        return (new PermitVerdict(false, $"no answer from human in {minutes} minutes", questionId), false, "timeout");
    }

    async Task<(PermitVerdict Verdict, bool Allowed, string By)> WaitForHumanAsync(MessageDto question, long start, TimeSpan timeout,
        CancellationTokenSource deadline, CancellationToken token, CancellationToken ct)
    {
        var ignored = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            List<MessageDto> thread;
            try
            {
                thread = await api.ThreadAsync(projectId, question.Thread, token);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                return TimedOut(question.Id);
            }
            // The deadline first (PR #14): an answer read after it, even a yes, is a timeout deny.
            if (time.GetElapsedTime(start) >= timeout)
            {
                return TimedOut(question.Id);
            }
            foreach (var answer in thread.Where(m => m.Type == MessageType.Answer && m.ReplyTo == question.Id))
            {
                if (answer.From == Identity.Human)
                {
                    var allowed = IsYes(answer.Body);
                    var message = allowed ? null : $"human said: {OneLine(answer.Body, MaxArguments)}";
                    return (new PermitVerdict(allowed, message, question.Id), allowed, Identity.Human);
                }
                // Only the human decides: an answer from anyone else is recorded and ignored.
                if (ignored.Add(answer.Id))
                {
                    journal.Log("permission_ignored", new Dictionary<string, string?>
                    {
                        ["questionId"] = question.Id,
                        ["from"] = answer.From,
                    });
                }
            }
            try
            {
                await Task.Delay(poll, time, token);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                return TimedOut(question.Id);
            }
        }
    }

    /// <summary>The first word of the answer is a yes word (yes, y, si, sì, allow, ok), case and punctuation aside.</summary>
    public static bool IsYes(string answer)
    {
        var first = answer.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (first is null)
            return false;
        return YesWords.Contains(first.TrimEnd('.', ',', '!', ';', ':').ToLowerInvariant());
    }

    /// <summary>
    /// <paramref name="text"/> in double quotes, JSON-style: quote, backslash, \n, \r, \t escaped; every other control,
    /// format (bidi overrides, zero-width), line/paragraph separator or lone surrogate as \uXXXX; the rest as is. Longer
    /// than <paramref name="max"/> characters: the first <paramref name="max"/>, then "[truncated: N characters]".
    /// </summary>
    public static string Quote(string text, int max)
    {
        var cut = text.Length > max;
        var shown = cut ? text[..(char.IsHighSurrogate(text[max - 1]) ? max - 1 : max)] : text;
        var sb = new StringBuilder(shown.Length + 2).Append('"');
        for (var i = 0; i < shown.Length; i++)
        {
            var c = shown[i];
            var paired = char.IsHighSurrogate(c) ? i + 1 < shown.Length && char.IsLowSurrogate(shown[i + 1])
                : char.IsLowSurrogate(c) && i > 0 && char.IsHighSurrogate(shown[i - 1]);
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    var category = char.GetUnicodeCategory(c);
                    if (char.IsControl(c) || category is UnicodeCategory.Format or UnicodeCategory.LineSeparator
                        or UnicodeCategory.ParagraphSeparator || (char.IsSurrogate(c) && !paired))
                    {
                        sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(c);
                    }
                    break;
            }
        }
        sb.Append('"');
        if (cut)
        {
            sb.Append(" [truncated: ").Append(text.Length.ToString(CultureInfo.InvariantCulture)).Append(" characters]");
        }
        return sb.ToString();
    }

    /// <summary>
    /// Control and Unicode format characters (line breaks, ESC, NUL, bidi overrides, zero-width) become spaces, whitespace collapses to single spaces, and the text is
    /// cut at <paramref name="max"/> characters with an ellipsis.
    /// </summary>
    static string OneLine(string text, int max)
    {
        var flat = AdapterText.Flatten(text);
        return flat.Length <= max ? flat : string.Concat(flat.AsSpan(0, max - 1), "…");
    }
}
