using System.Text.Json;
using System.Text.Json.Nodes;
using AgentTeam.Cli.Client;

namespace AgentTeam.Cli.Runner.Permit;

/// <summary>One permission request's context: the agent (with its rules and timeouts) and how to ask the human.</summary>
public sealed class PermitSession(AgentSpec agent, Func<PermitRequest, CancellationToken, Task<PermitVerdict>> decide, IDisposable? owned = null)
    : IDisposable
{
    public AgentSpec Agent => agent;

    public Task<PermitVerdict> DecideAsync(PermitRequest request, CancellationToken ct) => decide(request, ct);

    public void Dispose() => owned?.Dispose();

    /// <summary>A session that asks through <paramref name="api"/> (disposed with the session).</summary>
    public static PermitSession Create(
        TeamApiClient api, string projectId, AgentSpec agent, IPermitJournal journal, TimeProvider time, TimeSpan poll)
    {
        var decision = new PermitDecision(api, projectId, agent, journal, time, poll);
        return new PermitSession(agent, decision.DecideAsync, api);
    }

    /// <summary>The arguments shown to the human: the command, the path or the URL; otherwise the input as JSON.</summary>
    public static string ArgumentsOf(JsonElement input)
    {
        if (input.ValueKind == JsonValueKind.Object)
        {
            foreach (var key in (string[])["command", "file_path", "path", "fileName", "url", "pattern"])
            {
                if (input.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s)
                    return s;
            }
        }
        return input.ValueKind == JsonValueKind.Undefined ? "" : input.GetRawText();
    }

    /// <summary>`{"behavior":"deny","message":…}`.</summary>
    public static JsonObject Deny(string? message) => new() { ["behavior"] = "deny", ["message"] = message ?? "denied" };
}

/// <summary>permit's traces in the runner folder: permission.json while a question waits, events in log.jsonl.</summary>
public sealed class RunnerJournal(RunnerFiles files) : IPermitJournal
{
    // pr-t14 review 2: a new question keeps the expired ones whose notice is not sent yet.
    public void QuestionPending(PendingQuestion pending) =>
        Save(new PendingPermission(pending.QuestionId, pending.Tool, pending.Since, Current()?.Expired));

    public void QuestionExpired(string questionId)
    {
        if (Current() is { } current && current.QuestionId == questionId)
        {
            Save(new PendingPermission(null, null, null, [.. current.Expired ?? [], questionId]));
        }
    }

    public void QuestionClosed(string questionId)
    {
        if (Current() is not { } current)
        {
            return;
        }
        var expired = (current.Expired ?? []).Where(id => id != questionId).ToList();
        Save(current.QuestionId == questionId
            ? new PendingPermission(null, null, null, expired)
            : current with { Expired = expired });
    }

    /// <summary>permission.json; an unreadable file is not ours to keep or close.</summary>
    PendingPermission? Current()
    {
        try
        {
            return files.ReadPermission();
        }
        catch (RunnerException)
        {
            return null;
        }
    }

    void Save(PendingPermission permission)
    {
        if (permission.QuestionId is null && permission.Expired is not { Count: > 0 })
        {
            files.ClearPermission();
        }
        else
        {
            files.WritePermission(permission);
        }
    }

    public void Log(string name, IReadOnlyDictionary<string, string?> fields)
    {
        var entry = new JsonObject();
        foreach (var (key, value) in fields)
            entry[key] = value;
        files.LogEvent(name, entry);
    }
}
