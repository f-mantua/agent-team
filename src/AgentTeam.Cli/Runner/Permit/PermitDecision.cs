using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentTeam.Cli.Client;
using AgentTeam.Cli.Config;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Runner.Permit;

/// <summary>
/// What an agent's CLI wants to do: tool, its input, and the folder it runs in. <see cref="Fields"/> are what the human
/// sees: every input field, shown whole (HOTFIX-005). T-17: the old single "arguments" fallback is gone.
/// </summary>
public sealed record PermitRequest(string Tool, IReadOnlyList<KeyValuePair<string, string>> Fields, string Cwd)
{
    /// <summary>Every field of <paramref name="input"/>: strings as they are, other values as their JSON text.</summary>
    public static PermitRequest FromInput(string tool, JsonElement input, string cwd)
    {
        List<KeyValuePair<string, string>> fields = input.ValueKind switch
        {
            JsonValueKind.Object => [.. input.EnumerateObject().Select(p => KeyValuePair.Create(p.Name,
                p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()! : p.Value.GetRawText()))],
            JsonValueKind.Undefined => [],
            _ => [KeyValuePair.Create("input", input.GetRawText())],
        };
        return new PermitRequest(tool, fields, cwd);
    }
}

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

    /// <summary>
    /// The question was denied on timeout and its expired notice is not sent yet (T-14): `permission.json` stays, marked
    /// expired, so the runner sends the notice at turn end if permit exits first. Only if it still names that question.
    /// </summary>
    void QuestionExpired(string questionId);

    /// <summary>That question is closed (delete `permission.json`, only if it still names it: a newer one may be waiting).</summary>
    void QuestionClosed(string questionId);

    /// <summary>010: a delegated request waits for the lead, the undo window or the human (write `permission.json`).</summary>
    void PermissionPending(PermissionDto permission, DateTimeOffset since)
    {
    }

    /// <summary>010: that request is final (delete `permission.json`, only if it still names it).</summary>
    void PermissionClosed(string permissionId)
    {
    }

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

    public void QuestionExpired(string questionId)
    {
    }

    public void QuestionClosed(string questionId)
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
public sealed partial class PermitDecision(
    TeamApiClient api, string projectId, AgentSpec agent, IPermitJournal journal, TimeProvider time, TimeSpan poll)
{
    /// <summary>Longest part of a human's answer repeated to the agent.</summary>
    public const int MaxAnswerEcho = 500;

    /// <summary>Longest tool name shown to the human.</summary>
    public const int MaxTool = 100;

    /// <summary>
    /// Longest question; longer: denied without asking. Every field is shown whole, never summarized (PR #15 review 2:
    /// what human reads is what they approve).
    /// </summary>
    public const int MaxQuestion = 8000;

    /// <summary>The verdict when the request cannot be shown whole.</summary>
    public const string TooLong = "request too long to show; ask human in a message";

    /// <summary>How long the expired notice may take, after the verdict was given.</summary>
    public static readonly TimeSpan NoticeLimit = TimeSpan.FromSeconds(5);

    public async Task<PermitVerdict> DecideAsync(PermitRequest request, CancellationToken ct)
    {
        // Every call, polling included, ends at the deadline (PR #14 second review): a stalled response must not hold
        // the deny past permissionTimeoutMinutes. Monotonic: the TimeProvider's clock, not the wall clock.
        // HOTFIX-005 (4): what cannot be shown whole cannot be approved: no question, a deny.
        var (body, complete) = Describe(request);
        if (!complete)
        {
            journal.Log("permission", new Dictionary<string, string?> { ["questionId"] = null, ["verdict"] = "deny", ["by"] = "too_long" });
            return new PermitVerdict(false, TooLong, null);
        }
        if (agent.Delegation.IsOn)
        {
            return await new DelegatedDecision(api, projectId, agent, journal, time, poll).DecideAsync(request, Action(request).Text, ct);
        }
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
            // really holds visible (line breaks, tabs, bidi overrides as escapes; spaces kept); never cut (HOTFIX-005).
            Body = body,
            // 007: the board shows the countdown and refuses an answer nobody waits for. A 1.1 server ignores the field.
            ExpiresAt = time.GetUtcNow() + timeout,
            }, linked.Token);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            return TimedOut(null).Verdict;
        }
        journal.QuestionPending(new PendingQuestion(question.Id, request.Tool, time.GetUtcNow()));
        var expired = false;
        try
        {
            var verdict = await WaitForHumanAsync(question, start, timeout, deadline, linked.Token, ct);
            journal.Log("permission", new Dictionary<string, string?>
            {
                ["questionId"] = question.Id,
                ["verdict"] = verdict.Allowed ? "allow" : "deny",
                ["by"] = verdict.By,
            });
            expired = verdict.By == "timeout";
            return expired
                ? verdict.Verdict with { AfterReply = () => NoticeAsync(question.Id) }
                : verdict.Verdict;
        }
        finally
        {
            if (expired)
            {
                journal.QuestionExpired(question.Id);
            }
            else
            {
                journal.QuestionClosed(question.Id);
            }
        }
    }

    /// <summary>
    /// Closes a permission question nobody answered (contracts/permit.md): a status to human in its thread, so it does
    /// not stay open in their inbox. Best effort: the verdict is already deny.
    /// </summary>
    public static async Task<bool> ExpiredAsync(TeamApiClient api, string projectId, string agent, string questionId, CancellationToken ct)
    {
        try
        {
            await api.SendAsync(projectId, new SendMessageRequest
            {
                To = [Identity.Human],
                Type = MessageType.Status,
                Thread = $"perm-{agent}",
                ReplyTo = questionId,
                Body = ExpiryNotice.Body(questionId),
            }, ct);
            return true;
        }
        catch (CliException)
        {
            return false;
        }
    }

    /// <summary>The expired notice, bounded by <see cref="NoticeLimit"/>; never throws.</summary>
    async Task NoticeAsync(string questionId)
    {
        using var bound = new CancellationTokenSource(NoticeLimit, time);
        try
        {
            if (await ExpiredAsync(api, projectId, agent.Name, questionId, bound.Token))
            {
                journal.QuestionClosed(questionId);
            }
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
                // T-14 (review 9): only the replies to this question, not perm-<agent> with every permission ever asked.
                thread = await api.ThreadAsync(projectId, question.Thread, token, replyTo: question.Id);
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
                    var message = allowed ? null : $"human said: {OneLine(answer.Body, MaxAnswerEcho)}";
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

    /// <summary>
    /// The whole answer is one yes word (yes, y, si, sì, ok), case, surrounding spaces and trailing punctuation aside
    /// (HOTFIX-005: "yes but not rm" is a no).
    /// </summary>
    public static bool IsYes(string answer) => YesAnswer.IsYes(answer);

    // \z, not $: .NET `$` also matches before a final \n (T-22).
    [GeneratedRegex(@"^[A-Za-z0-9_.-]{1,64}\z")]
    private static partial Regex PlainName();

    /// <summary>The question for <paramref name="request"/>, and whether it shows the request whole.</summary>
    (string Body, bool Complete) Describe(PermitRequest request)
    {
        var (text, complete) = Action(request);
        var body = $"Permission request from {agent.Name} ({agent.Cli}): {text}. Answer yes or no.";
        return (body, complete && body.Length <= MaxQuestion);
    }

    /// <summary>The whole action on one line: tool, every input, folder.</summary>
    static (string Text, bool Complete) Action(PermitRequest request)
    {
        var complete = true;
        string Shown(string text, int max)
        {
            var quoted = Quote(text, max, out var cut);
            complete &= !cut;
            return quoted;
        }
        var parts = request.Fields.Select(f =>
        {
            var name = PlainName().IsMatch(f.Key) ? f.Key : Shown(f.Key, 64);
            return $"{name}={Shown(f.Value, MaxQuestion)}";
        }).ToList();
        var text = $"tool {Shown(request.Tool, MaxTool)}, " +
                   $"input {(parts.Count == 0 ? "(none)" : string.Join(", ", parts))}, in {Shown(request.Cwd, MaxQuestion)}";
        return (text, complete);
    }

    /// <summary>
    /// <paramref name="text"/> in double quotes, JSON-style: quote, backslash, \n, \r, \t escaped; every other control,
    /// format (bidi overrides, zero-width), line/paragraph separator or lone surrogate as \uXXXX; the rest as is. Longer
    /// than <paramref name="max"/> characters: the first <paramref name="max"/>, then "[truncated: N characters]".
    /// </summary>
    public static string Quote(string text, int max) => Quote(text, max, out _);

    /// <inheritdoc cref="Quote(string, int)"/>
    public static string Quote(string text, int max, out bool cut)
    {
        cut = text.Length > max;
        var shown = cut ? text[..(char.IsHighSurrogate(text[max - 1]) ? max - 1 : max)] : text;
        var sb = new StringBuilder(shown.Length + 2).Append('"');
        for (var i = 0; i < shown.Length; i++)
        {
            var c = shown[i];
            if (char.IsHighSurrogate(c) && i + 1 < shown.Length && char.IsLowSurrogate(shown[i + 1]))
            {
                // A pair is one character (PR #15 review 1): a supplementary format character (Unicode tags) is escaped whole.
                var low = shown[++i];
                if (Output.TerminalWriter.IsInvisible(new Rune(c, low)))
                {
                    sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture))
                        .Append("\\u").Append(((int)low).ToString("x4", CultureInfo.InvariantCulture));
                }
                else
                {
                    sb.Append(c).Append(low);
                }
                continue;
            }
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
                        or UnicodeCategory.ParagraphSeparator || char.IsSurrogate(c))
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
