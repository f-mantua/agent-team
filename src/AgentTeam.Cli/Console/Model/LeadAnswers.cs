using System.Globalization;
using System.Text;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Console.Model;

/// <summary>010: an action a lead approved that has not run yet: the human can still block it.</summary>
public sealed record UndoWindow(string ProjectId, PermissionDto Permission)
{
    public DateTimeOffset EndsAt => Permission.UndoUntil ?? DateTimeOffset.MinValue;

    /// <summary>The agent that asked, as shown.</summary>
    public string Agent => AgentActivity.Name(Permission.Agent);

    /// <summary>`architect: part of the task`.</summary>
    public string Approval => Permission.Answers.LastOrDefault(a => a.Verdict == PermissionVerdict.Approve) is { } a
        ? $"{AgentActivity.Name(a.By)}: {AgentActivity.OneLine(a.Reason ?? "")}" : "";

    /// <summary>`0:24`, whole seconds rounded up; "ending" once it is over and the agent has not asked again yet.</summary>
    public string TimeLeft(DateTimeOffset now)
    {
        var seconds = (int)Math.Ceiling((EndsAt - now).TotalSeconds);
        return seconds <= 0 ? "ending" : string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}:{seconds % 60:00}");
    }
}

/// <summary>A line of the feed: a message, or an answer to a permission request. The texts are built only when shown.</summary>
public sealed record FeedEntry(string Key, DateTimeOffset At, bool IsAnswer, Func<string> Text, Func<string> Title, Func<string> Full);

/// <summary>010 T026: the leads' answers and the human's blocks, as lines among the messages of the feed.</summary>
public static class LeadAnswers
{
    /// <summary>The project's messages and answers, in time order.</summary>
    public static IReadOnlyList<FeedEntry> Feed(ProjectSnapshot snapshot) =>
    [
        .. snapshot.Feed.Select(m => new FeedEntry("msg:" + m.Id, m.CreatedAt, false, () => AgentActivity.FeedLine(m), () => AgentActivity.Title(m),
                () => AgentActivity.FullText(m)))
            .Concat(snapshot.Permissions.SelectMany(Entries))
            .OrderBy(e => e.At), // stable: what came at the same moment keeps its order
    ];

    /// <summary>The action asked for, on one line, without the word every request starts with.</summary>
    public static string Action(PermissionDto p) =>
        AgentActivity.OneLine(p.Request.StartsWith("tool ", StringComparison.Ordinal) ? p.Request["tool ".Length..] : p.Request);

    public static string Title(PermissionDto p) => $"{AgentActivity.Name(p.Agent)}: permission request";

    /// <summary>All there is to know of a request. Each text is on its own line and has no line breaks: none can pass for another.</summary>
    public static string FullText(PermissionDto p)
    {
        var text = new StringBuilder()
            .Append("request: ").Append(ConsoleText.SafeOneLine(p.Request)).Append('\n')
            .Append("why it was asked: ").Append(ConsoleText.SafeOneLine(p.RouteReason)).Append('\n');
        if (p.Category is { } category)
        {
            text.Append("category: ").Append(ConsoleText.SafeOneLine(category)).Append('\n');
        }
        if (p.Task is { } task)
        {
            text.Append("task: ").Append(ConsoleText.SafeOneLine(task)).Append('\n');
        }
        foreach (var a in p.Answers)
        {
            text.Append(a.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss ", CultureInfo.InvariantCulture))
                .Append(AgentActivity.Name(a.By)).Append(": ").Append(a.Verdict.ToString().ToLowerInvariant())
                .Append(a.Reason is null ? "" : ": " + ConsoleText.SafeOneLine(a.Reason)).Append('\n');
        }
        return text.Append("outcome: ").Append(Outcome(p)).Append(p.Message is null ? "" : ": " + ConsoleText.SafeOneLine(p.Message)).ToString();
    }

    /// <summary>An answer of the human to a question is a message already; one given before any question was asked is not.</summary>
    private static IEnumerable<FeedEntry> Entries(PermissionDto p) => p.Answers
        .Select((a, i) => (Answer: a, Index: i))
        .Where(x => !IsHuman(x.Answer) || p.QuestionId is null)
        .Select(x => new FeedEntry($"perm:{p.Id}:{x.Index.ToString(CultureInfo.InvariantCulture)}", x.Answer.At, true,
            () => Line(p, x.Answer), () => Title(p), () => FullText(p)));

    /// <summary>`architect approved be-dev [blocked]: part of the task · "Bash", input …`: what the width cuts comes last.</summary>
    private static string Line(PermissionDto p, PermissionAnswerDto a)
    {
        var agent = AgentActivity.Name(p.Agent);
        var did = a.Verdict switch
        {
            PermissionVerdict.Approve => $"approved {agent}",
            PermissionVerdict.Deny => $"denied {agent}",
            PermissionVerdict.Escalate => $"passed {agent} to human",
            _ => $"blocked {agent}",
        };
        // A no, a block and the human's yes are the outcome.
        var outcome = !IsHuman(a) && a.Verdict is PermissionVerdict.Approve or PermissionVerdict.Escalate ? $" [{Outcome(p)}]" : "";
        return $"{AgentActivity.Name(a.By)} {did}{outcome}{(a.Reason is null ? "" : ": " + AgentActivity.OneLine(a.Reason))} · {Action(p)}";
    }

    private static string Outcome(PermissionDto p) => p.State switch
    {
        PermissionState.Lead => "waiting for a lead",
        PermissionState.Undo => "not run yet",
        PermissionState.Human => "waiting for you",
        _ => p.State.ToString().ToLowerInvariant(),
    };

    private static bool IsHuman(PermissionAnswerDto a) => AgentActivity.SameAgent(a.By, "human");
}
