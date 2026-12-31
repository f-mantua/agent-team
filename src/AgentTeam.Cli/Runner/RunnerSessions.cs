using AgentTeam.Contracts;
using System.Text.Json.Nodes;

namespace AgentTeam.Cli.Runner;

public sealed partial class RunnerLoop
{
    string sessionBrief = "";

    List<MessageDto> earlierUnacked = [];

    async Task<string> BuildBriefAsync(CancellationToken ct)
    {
        if (state.SessionCreated || state.LastResetReason == null) return "";
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bounded.CancelAfter(TimeSpan.FromSeconds(3));
        List<SessionTask> tasks = [];
        try
        {
            var mine = await api!.ListTasksAsync(projectId, null, true, bounded.Token);
            tasks = [.. mine.Where(t => t.Status is TaskState.Doing or TaskState.Review or TaskState.Blocked)
                .OrderByDescending(t => t.UpdatedAt).Take(20).Select(t => new SessionTask(t, null))];
            // Keep the task list even if a thread read times out.
            for (var i = 0; i < tasks.Count; i++)
            {
                var latest = await LatestHandoffAsync(tasks[i].Task.Number, bounded.Token);
                tasks[i] = tasks[i] with { Handoff = latest };
            }
        }
        catch (CliException) { }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        return SessionBrief.Build(tasks, earlierUnacked);
    }

    async Task<MessageDto?> LatestHandoffAsync(string number, CancellationToken ct)
    {
        bool Mine(string address) => AgentTeam.Core.Domain.Address.TryParse(address, out var from) && from.Name == agent.Name;
        var direct = await api!.ThreadAsync(projectId, number, ct);
        var comments = await api.ThreadAsync(projectId, AgentTeam.Core.Services.CommentService.ThreadOf(number), ct);
        return direct.Concat(comments)
            .Where(m => m.Type == MessageType.Handoff && (Mine(m.From) || m.Recipients.Any(Mine)))
            .MaxBy(m => m.Id, StringComparer.Ordinal);
    }

    // A file containing only expired notices has no pending question.
    bool CanReset => !state.TurnInProgress && (!File.Exists(files.PermissionPath) ||
        files.TryReadPermission() is { QuestionId: null, PermissionId: null, Expired.Count: > 0 });

    // Recheck under the session lock after every hold, including an attach during the hold.
    bool IdleExpired()
    {
        if (!state.SessionCreated || agent.FreshAfterIdleMinutes is not int threshold ||
            state.LastTurn?.EndedAt is not { } end) return false;
        var now = time.GetUtcNow();
        if (files.LastDetach() is { } detached && detached > end && detached <= now) end = detached;
        return (now - end).TotalMinutes > threshold;
    }

    // Caller holds the same session lock as attach. Retire server context after releasing it.
    void ResetSession(string reason)
    {
        var now = time.GetUtcNow();
        Save(state with
        {
            SessionId = options.Adapter.SessionIdFromCli ? "" : Guid.NewGuid().ToString(),
            SessionCreated = false,
            SessionStartedAt = null,
            LastResetAt = now,
            LastResetReason = reason,
            ResetsToday = state.ResetsOn(now) + 1,
            ContextTokens = null,
            ContextRetirePending = true,
        });
        Log("session_reset", new JsonObject { ["reason"] = reason });
    }

    async Task<bool> RotateAsync(string reason, CancellationToken ct)
    {
        var (session, held, waited) = await new SessionWait(this).AcquireSessionAsync([], ct);
        using (session)
        {
            if (session == null || StopRequested()) return false;
            // Without an attach, scanning the inbox would replay old unacked work after restart.
            // Attach may have read more messages without acknowledging them since the last poll.
            carried = waited ? await StillUnackedAsync(held, ct) : held;
            if (reason != "manual" && !CanReset) return true;
            ResetSession(reason);
        }
        return await RetireContextAsync(ct);
    }
}
