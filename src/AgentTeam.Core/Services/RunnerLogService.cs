using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>
/// 007 (research R7-R9): what an agent's runner reports about itself, for the board's agent view. The runner uploads
/// readable lines and turn summaries; the human (session or board link) and the agent itself read them back.
/// </summary>
public sealed class RunnerLogService(ITeamStore store, EventService events)
{
    /// <summary>At most this many lines are kept per agent (the oldest go first).</summary>
    public const int KeepLines = 2000;

    /// <summary>At most this many turns are kept per agent.</summary>
    public const int KeepTurns = 50;

    public const int DefaultLimit = 500;
    public const int MaxLimit = 2000;

    /// <summary>The marker at the end of a text that was cut to <see cref="RunnerLogUploadRequest.MaxTextLength"/>.</summary>
    public const string CutMarker = " …[cut]";

    /// <summary>Stores a batch from the runner of <paramref name="agentName"/>; only that agent itself may upload.</summary>
    public async Task<RunnerLogUploadResponse> UploadAsync(Agent caller, string agentName, RunnerLogUploadRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (caller.IsHuman || !string.Equals(caller.Name, agentName, StringComparison.Ordinal))
        {
            throw TeamException.Of(ErrorCodes.Forbidden, "Only an agent can upload its own runner log.", ("agent", agentName));
        }
        if (request.Lines.Count > RunnerLogUploadRequest.MaxLines)
        {
            throw TeamException.Validation($"At most {RunnerLogUploadRequest.MaxLines} lines per call.", ("field", "lines"));
        }
        if (request.Turns.Count > KeepTurns)
        {
            throw TeamException.Validation($"At most {KeepTurns} turns per call.", ("field", "turns"));
        }
        if (request.Gap < 0)
        {
            throw TeamException.Validation("gap must not be negative.", ("field", "gap"));
        }
        if (request.Lines.Any(l => l.Kind == RunnerLogKind.Gap))
        {
            throw TeamException.Validation("Lines of kind 'gap' are made from the gap field.", ("field", "lines"));
        }

        var lines = new List<RunnerLogLineDto>(request.Lines.Count + 1);
        if (request.Gap > 0)
        {
            var at = request.Lines.Count > 0 ? request.Lines[0].At : request.RunnerStartedAt;
            lines.Add(new RunnerLogLineDto
            {
                At = at,
                Kind = RunnerLogKind.Gap,
                Text = $"{request.Gap} line{(request.Gap == 1 ? "" : "s")} dropped by the runner",
            });
        }
        lines.AddRange(request.Lines.Select(l => l with { Seq = 0, Text = Cut(l.Text) }));
        var turns = request.Turns.Select(t => t with { RunnerStartedAt = request.RunnerStartedAt, Outcome = t.Outcome is { } o ? Cut(o) : null }).ToList();

        var stored = await store.WriteAsync(async s =>
        {
            _ = await s.Agents.GetAsync(caller.ProjectId, agentName)
                ?? throw TeamException.NotFound(ErrorCodes.AgentNotFound, $"Agent '{agentName}' not found.", ("agent", agentName));
            var saved = await s.RunnerLog.AppendLinesAsync(caller.ProjectId, agentName, lines, KeepLines);
            if (turns.Count > 0)
            {
                await s.RunnerLog.UpsertTurnsAsync(caller.ProjectId, agentName, request.RunnerStartedAt, turns, KeepTurns);
            }
            return saved;
        }, ct);

        if (stored.Count > 0)
        {
            events.PublishTransient(caller.ProjectId, agentName, EventKinds.RunnerLog, new { agent = agentName, lines = stored });
        }
        foreach (var turn in turns)
        {
            events.PublishTransient(caller.ProjectId, agentName, EventKinds.RunnerTurn, new { agent = agentName, turn });
        }
        return new RunnerLogUploadResponse(stored.Count > 0 ? stored[^1].Seq : 0);
    }

    /// <summary>The agent's lines after <paramref name="after"/>, oldest first. The human or the agent itself.</summary>
    public async Task<RunnerLogDto> GetLogAsync(Agent caller, string agentName, long after, int? limit, CancellationToken ct = default)
    {
        var take = limit ?? DefaultLimit;
        if (take is < 1 or > MaxLimit)
        {
            throw TeamException.Validation($"limit must be between 1 and {MaxLimit}.", ("field", "limit"));
        }
        if (after < 0)
        {
            throw TeamException.Validation("after must not be negative.", ("field", "after"));
        }
        RequireReader(caller, agentName);
        return await store.ReadAsync(async s =>
        {
            await RequireAgentAsync(s, caller.ProjectId, agentName);
            return new RunnerLogDto
            {
                Lines = await s.RunnerLog.ListLinesAsync(caller.ProjectId, agentName, after, take),
                HasRunner = await s.RunnerLog.HasAnyAsync(caller.ProjectId, agentName),
            };
        }, ct);
    }

    /// <summary>The agent's turns, newest first, at most <see cref="KeepTurns"/>.</summary>
    public async Task<RunnerTurnsDto> GetTurnsAsync(Agent caller, string agentName, CancellationToken ct = default)
    {
        RequireReader(caller, agentName);
        return await store.ReadAsync(async s =>
        {
            await RequireAgentAsync(s, caller.ProjectId, agentName);
            return new RunnerTurnsDto(await s.RunnerLog.ListTurnsAsync(caller.ProjectId, agentName, KeepTurns));
        }, ct);
    }

    private static void RequireReader(Agent caller, string agentName)
    {
        if (!caller.IsHuman && !string.Equals(caller.Name, agentName, StringComparison.Ordinal))
        {
            throw TeamException.Of(ErrorCodes.Forbidden, "An agent reads only its own runner log.", ("agent", agentName));
        }
    }

    private static async Task RequireAgentAsync(IStoreSession s, string projectId, string agentName)
    {
        if (await s.Agents.GetAsync(projectId, agentName) is null)
        {
            throw TeamException.NotFound(ErrorCodes.AgentNotFound, $"Agent '{agentName}' not found.", ("agent", agentName));
        }
    }

    private static string Cut(string text) =>
        text.Length <= RunnerLogUploadRequest.MaxTextLength
            ? text
            : string.Concat(text.AsSpan(0, RunnerLogUploadRequest.MaxTextLength - CutMarker.Length), CutMarker);
}
