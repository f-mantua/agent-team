using AgentTeam.Cli.Client;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Runner.Permit;

/// <summary>
/// The decision with delegation on (010, contracts/delegation.md §4): permit classifies the action, the server holds the
/// request and decides every change of it, permit polls until the state is final. Any failure is a deny.
/// </summary>
sealed class DelegatedDecision(TeamApiClient api, string projectId, AgentSpec agent, IPermitJournal journal, TimeProvider time, TimeSpan poll)
{
    /// <summary>How long telling the server that nobody waits any more may take; it finds out by itself after 30 s.</summary>
    static readonly TimeSpan CancelLimit = TimeSpan.FromSeconds(5);

    /// <summary><paramref name="action"/>: the whole request on one line, as people read it.</summary>
    public async Task<PermitVerdict> DecideAsync(PermitRequest request, string action, CancellationToken ct)
    {
        var c = await Classifier.ClassifyAsync(agent, request, ct);
        if (c.Route == ActionRoute.Allow)
        {
            journal.Log("permission", new Dictionary<string, string?>
            {
                ["permissionId"] = null, ["verdict"] = "allow", ["by"] = "profile", ["reason"] = c.Reason, ["request"] = action,
            });
            return new PermitVerdict(true, null, null);
        }
        var settings = agent.Delegation;
        // The server ends every phase itself; this only bounds a server that never does.
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(agent.LongestPermissionMinutes + 0.5), time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
        PermissionDto? p = null;
        try
        {
            p = await api.CreatePermissionAsync(projectId, new CreatePermissionRequest
            {
                Tool = request.Tool,
                Request = action,
                Route = c.Route == ActionRoute.Lead ? PermissionRoute.Lead : PermissionRoute.Human,
                Reason = c.Reason,
                Category = c.Category,
                LeadMinutes = settings.LeadTimeoutMinutes,
                UndoSeconds = settings.UndoSeconds,
                HumanMinutes = agent.PermissionTimeoutMinutes,
            }, linked.Token);
            PermissionState? shown = null;
            while (p.State is PermissionState.Lead or PermissionState.Undo or PermissionState.Human)
            {
                if (p.State != shown)
                {
                    journal.PermissionPending(p, time.GetUtcNow());
                    shown = p.State;
                }
                await Task.Delay(poll, time, linked.Token);
                p = await api.PermissionAsync(projectId, p.Id, linked.Token);
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            await CancelAsync(p);
            return Closed(p, false, "timeout", "nobody answered in time");
        }
        catch
        {
            await CancelAsync(p);
            if (p is not null)
            {
                journal.PermissionClosed(p.Id);
            }
            throw;
        }
        var allowed = p.State == PermissionState.Allowed;
        return Closed(p, allowed, p.Answers.LastOrDefault()?.By ?? "timeout", allowed ? null : p.Message ?? "denied");
    }

    PermitVerdict Closed(PermissionDto? p, bool allowed, string by, string? message)
    {
        journal.Log("permission", new Dictionary<string, string?>
        {
            ["permissionId"] = p?.Id, ["verdict"] = allowed ? "allow" : "deny", ["by"] = by, ["category"] = p?.Category,
        });
        if (p is not null)
        {
            journal.PermissionClosed(p.Id);
        }
        return new PermitVerdict(allowed, message, p?.QuestionId);
    }

    async Task CancelAsync(PermissionDto? p)
    {
        if (p is null)
        {
            return;
        }
        using var bound = new CancellationTokenSource(CancelLimit);
        try
        {
            await api.CancelPermissionAsync(projectId, p.Id, bound.Token);
        }
        catch (Exception ex) when (ex is CliException or OperationCanceledException)
        {
        }
    }
}
