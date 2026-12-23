using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>Agents: join/resume, authentication, status (data-model.md Agent, docs/protocol/v1.md §7).</summary>
public sealed class AgentService(ITeamStore store, TimeProvider time, ITokenService tokens, IInboxNotifier notifier, EventService events)
{
    /// <summary>Threshold beyond which an agent with no activity and no open waits is offline.</summary>
    public static readonly TimeSpan OfflineAfter = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan TouchThrottle = TimeSpan.FromSeconds(5);

    // Internal provisioning for trusted in-process callers. Network adapters always use EnrollAsync.
    public Task<JoinResponse> JoinAsync(string projectId, JoinRequest request, CancellationToken ct = default) =>
        JoinCoreAsync(projectId, request, null, false, ct);

    public Task<JoinResponse> EnrollAsync(string projectId, JoinRequest request, string? bearer, CancellationToken ct) =>
        JoinCoreAsync(projectId, request, bearer, true, ct);

    private async Task<JoinResponse> JoinCoreAsync(string projectId, JoinRequest request, string? bearer, bool authenticate, CancellationToken ct)
    {
        var name = (request.Name ?? "").Trim().ToLowerInvariant();
        var role = (request.Role ?? "").Trim().ToLowerInvariant();
        var teamName = string.IsNullOrWhiteSpace(request.Team) ? Names.DefaultTeam : request.Team.Trim().ToLowerInvariant();
        Names.ValidateAgent(name);
        Names.ValidateRole(role);
        var token = tokens.NewToken();
        var now = time.GetUtcNow();

        var (agent, resumed, recorded) = await store.WriteAsync(async s =>
        {
            await s.RequireProjectAsync(projectId);
            if (authenticate)
                await AdmissionService.CheckJoinAsync(s, projectId, new(name, role, teamName),
                    request.Invitation is null ? null : tokens.Hash(request.Invitation),
                    bearer is null ? null : tokens.Hash(bearer), time.GetUtcNow());
            if (await s.Teams.GetAsync(projectId, teamName) is null)
            {
                throw TeamException.NotFound(ErrorCodes.TeamNotFound,
                    $"Team '{teamName}' does not exist. Create it with 'team team create {teamName}'.", ("team", teamName));
            }
            var existing = await s.Agents.GetAsync(projectId, name);
            Agent result;
            if (existing is not null)
            {
                if (existing.Role != role || existing.Team != teamName)
                {
                    throw TeamException.Conflict(ErrorCodes.AgentNameConflict,
                        $"The name '{name}' is already used in the project by a '{existing.Role}' agent of team '{existing.Team}'.",
                        ("name", name), ("role", existing.Role), ("team", existing.Team));
                }
                // Resume: a session is added; existing ones (e.g. MCP + CLI) remain valid.
                result = existing with
                {
                    CliKind = request.CliKind,
                    LastSeenAt = now,
                    LeftAt = null,
                };
                await s.Agents.UpdateAsync(result);
                await s.Agents.AddTokenAsync(projectId, name, tokens.Hash(token), now);
            }
            else
            {
                result = new Agent(projectId, name, teamName, role, request.CliKind, tokens.Hash(token),
                    AgentStatus.Idle, now, now, null);
                await s.Agents.InsertAsync(result);
            }
            var e = await events.RecordAsync(s, projectId, name, EventKinds.AgentJoined, name,
                new { team = teamName, role, cliKind = request.CliKind, resumed = existing is not null });
            return (result, existing is not null, e);
        }, ct);

        events.Publish([recorded]);
        return new JoinResponse(ToDto(agent), token, resumed);
    }

    /// <summary>
    /// Identifies the agent from the token in the project's context and updates its last activity.
    /// Token of another project → forbidden_project; missing or unknown token → unauthorized.
    /// </summary>
    public async Task<Agent> ResolveAsync(string projectId, string? token, CancellationToken ct = default) =>
        (await ResolveCallerAsync(projectId, token, ct)).Agent;

    /// <summary>
    /// Like <see cref="ResolveAsync"/>, with the kind of token used; a board token older than
    /// <see cref="WebBoardService.LinkLifetime"/> is refused (unauthorized).
    /// </summary>
    public async Task<Caller> ResolveCallerAsync(string projectId, string? token, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            throw TeamException.Of(ErrorCodes.Unauthorized, "Missing token: run 'team join' or the 'join' tool.");
        }
        var hash = tokens.Hash(token);
        var match = await store.ReadAsync(async s =>
        {
            await s.RequireProjectAsync(projectId);
            var found = await s.Agents.FindByTokenHashAsync(projectId, hash);
            if (found is null)
            {
                var other = await s.Agents.FindProjectOfTokenAsync(hash);
                throw other is not null
                    ? TeamException.Of(ErrorCodes.ForbiddenProject, "This token belongs to another project.")
                    : TeamException.Of(ErrorCodes.Unauthorized, "Invalid token: run 'team join' again.");
            }
            return found;
        }, ct);
        if (match.Kind == TokenKind.Board && time.GetUtcNow() - match.CreatedAt > WebBoardService.LinkLifetime)
        {
            throw TeamException.Of(ErrorCodes.Unauthorized,
                "This board link has expired: run 'team board --web' in the project folder to get a new one.");
        }
        if (match.ExpiresAt is { } expiresAt && time.GetUtcNow() >= expiresAt)
        {
            await store.WriteAsync(async s =>
            {
                await s.Agents.RemoveExpiredTokensAsync(time.GetUtcNow());
                return 0;
            }, ct);
            throw TeamException.Of(ErrorCodes.Unauthorized,
                "This answer link has expired: run 'team board --web --answer' in the project folder to get a new one.");
        }
        var agent = match.Agent;

        var now = time.GetUtcNow();
        if (now - agent.LastSeenAt >= TouchThrottle)
        {
            agent = agent with { LastSeenAt = now };
            var touched = agent;
            await store.WriteAsync(async s =>
            {
                var current = await s.Agents.GetAsync(projectId, touched.Name);
                if (current is not null)
                {
                    await s.Agents.UpdateAsync(current with { LastSeenAt = now });
                }
                return 0;
            }, ct);
        }
        return new Caller(agent, match.Kind);
    }

    public async Task<AgentDto> AuthenticateAsync(string projectId, string token, CancellationToken ct = default) =>
        ToDto(await ResolveAsync(projectId, token, ct));

    public async Task<AgentDto> GetMeAsync(Agent caller, CancellationToken ct = default)
    {
        var current = await store.ReadAsync(s => s.Agents.GetAsync(caller.ProjectId, caller.Name), ct);
        return ToDto(current ?? caller);
    }

    public async Task<IReadOnlyList<AgentDto>> ListAsync(string projectId, string? team = null, CancellationToken ct = default)
    {
        var agents = await store.ReadAsync(async s =>
        {
            await s.RequireProjectAsync(projectId);
            return await s.Agents.ListAsync(projectId, team);
        }, ct);
        return [.. agents.Where(a => a.LeftAt is null).Select(ToDto)];
    }

    public async Task<AgentDto> SetStatusAsync(Agent caller, AgentStatus status, CancellationToken ct = default)
    {
        if (status is not (AgentStatus.Idle or AgentStatus.Busy))
        {
            throw TeamException.Validation("Status can only be set to 'idle' or 'busy'.", ("field", "status"));
        }
        var updated = await store.WriteAsync(async s =>
        {
            var current = await s.Agents.GetAsync(caller.ProjectId, caller.Name)
                ?? throw TeamException.NotFound(ErrorCodes.AgentNotFound, $"Agent '{caller.Name}' not found.");
            var next = current with { ManualStatus = status, LastSeenAt = time.GetUtcNow() };
            await s.Agents.UpdateAsync(next);
            return next;
        }, ct);
        return ToDto(updated);
    }

    public async Task LeaveAsync(Agent caller, CancellationToken ct = default)
    {
        var recorded = await store.WriteAsync(async s =>
        {
            var current = await s.Agents.GetAsync(caller.ProjectId, caller.Name)
                ?? throw TeamException.NotFound(ErrorCodes.AgentNotFound, $"Agent '{caller.Name}' not found.");
            await s.Agents.UpdateAsync(current with { LeftAt = time.GetUtcNow() });
            await s.Agents.RevokeTokensAsync(caller.ProjectId, caller.Name);
            return await events.RecordAsync(s, caller.ProjectId, caller.Name, EventKinds.AgentLeft, caller.Name);
        }, ct);
        events.Publish([recorded]);
    }

    public AgentDto ToDto(Agent a) => new()
    {
        Name = a.Name,
        Team = a.Team,
        Address = a.Address,
        Role = a.Role,
        CliKind = a.CliKind,
        Status = DeriveStatus(a),
        LastSeenAt = a.LastSeenAt,
        JoinedAt = a.JoinedAt,
    };

    public AgentStatus DeriveStatus(Agent a)
    {
        if (notifier.ActiveWaiters(a.ProjectId, a.Name) > 0)
        {
            return AgentStatus.Waiting;
        }
        if (!a.IsHuman && (a.LeftAt is not null || time.GetUtcNow() - a.LastSeenAt > OfflineAfter))
        {
            return AgentStatus.Offline;
        }
        return a.ManualStatus == AgentStatus.Busy ? AgentStatus.Busy : AgentStatus.Idle;
    }
}
