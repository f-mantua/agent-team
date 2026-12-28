using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.TestSupport;

/// <summary>
/// In-memory store for tests. Writes are serialized and work on a copy of the state that is published only if the
/// delegate completes without exceptions. T-17: moved out of Core, which no longer ships it.
/// </summary>
public sealed class InMemoryTeamStore : ITeamStore
{
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private State _state = new();

    public Task<T> ReadAsync<T>(Func<IStoreSession, Task<T>> work, CancellationToken ct = default) =>
        work(new Session(Volatile.Read(ref _state)));

    public async Task<T> WriteAsync<T>(Func<IStoreSession, Task<T>> work, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            var draft = _state.Clone();
            var result = await work(new Session(draft));
            Volatile.Write(ref _state, draft);
            return result;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private sealed class State
    {
        public Dictionary<string, Project> Projects { get; init; } = [];
        public Dictionary<(string, string), Team> Teams { get; init; } = [];
        public Dictionary<(string, string), Agent> Agents { get; init; } = [];
        /// <summary>token hash → (project, agent, kind)</summary>
        public Dictionary<string, (string ProjectId, string Agent, TokenKind Kind, DateTimeOffset At, DateTimeOffset? ExpiresAt)> Tokens { get; init; } = [];
        public Dictionary<(string, string), Message> Messages { get; init; } = [];
        public Dictionary<(string, string, string), Receipt> Receipts { get; init; } = [];
        public Dictionary<(string, string), BoardTask> Tasks { get; init; } = [];
        public List<TaskHistoryEntry> TaskHistory { get; init; } = [];
        public Dictionary<(string, string), Contract> Contracts { get; init; } = [];
        public Dictionary<(string, string, int), ContractVersion> ContractVersions { get; init; } = [];
        public Dictionary<(string, string, string), DateTimeOffset> Subscriptions { get; init; } = [];
        public Dictionary<(string, string), FileReservation> Reservations { get; init; } = [];
        public List<TeamEvent> Events { get; init; } = [];
        public Dictionary<(string, string), TaskComment> Comments { get; init; } = [];
        public Dictionary<(string, string), Permission> Permissions { get; init; } = [];
        public Dictionary<(string, string), List<RunnerLogLineDto>> RunnerLines { get; init; } = [];
        public Dictionary<(string, string, DateTimeOffset, int), RunnerTurnDto> RunnerTurns { get; init; } = [];

        public Dictionary<(string, string), UsageAttempt> Attempts { get; init; } = [];
        public Dictionary<(string, string, string, string), UsageSession> Sessions { get; init; } = [];
        public Dictionary<(string, string), UsageSession> Latest { get; init; } = [];

        public Dictionary<(string, string, string), UsageHold> Holds { get; init; } = [];
        public Dictionary<(string, string), UsagePolicy> Policies { get; init; } = [];
        public Dictionary<string,(string Project, InvitationRequest Binding, DateTimeOffset Expires)> Invitations { get; init; } = [];
        public (string Hash, DateTimeOffset Expires)? Admin { get; set; }
        public Dictionary<string,string> Device { get; init; } = [];
        public Dictionary<string,(string Project, SessionDto Session)> Revoked { get; init; } = [];
        public State Clone() => new()
        {
            Device = new(Device), Revoked = new(Revoked), Admin = Admin, Invitations = new(Invitations),
            Policies = new(Policies), Holds = new(Holds), Attempts = new(Attempts), Sessions = new(Sessions), Latest = new(Latest),
            RunnerLines = RunnerLines.ToDictionary(p => p.Key, p => new List<RunnerLogLineDto>(p.Value)),
            RunnerTurns = new(RunnerTurns),
            Projects = new(Projects),
            Teams = new(Teams),
            Agents = new(Agents),
            Tokens = new(Tokens),
            Messages = new(Messages),
            Receipts = new(Receipts),
            Tasks = new(Tasks),
            TaskHistory = [.. TaskHistory],
            Contracts = new(Contracts),
            ContractVersions = new(ContractVersions),
            Subscriptions = new(Subscriptions),
            Reservations = new(Reservations),
            Events = [.. Events],
            Comments = new(Comments),
            Permissions = new(Permissions),
        };
    }

    private sealed class Session(State s) : IStoreSession, ISessionRepository, IAdmissionRepository, IProjectRepository, ITeamRepository, IAgentRepository,
        IMessageRepository, ITaskRepository, IContractRepository, IReservationRepository, IEventRepository, ICommentRepository,
        IRunnerLogRepository, IUsageRepository, IPermissionRepository
    {
        public IPermissionRepository Permissions => this;
        Task IPermissionRepository.InsertAsync(Permission permission) { s.Permissions.Add((permission.ProjectId, permission.Id), permission); return Done; }
        Task IPermissionRepository.UpdateAsync(Permission permission) { s.Permissions[(permission.ProjectId, permission.Id)] = permission; return Done; }
        Task<Permission?> IPermissionRepository.GetAsync(string projectId, string id) => R(s.Permissions.GetValueOrDefault((projectId, id)));
        Task<IReadOnlyList<Permission>> IPermissionRepository.ListAsync(string projectId, bool openOnly, string? team, string? agent, int limit) =>
            R<IReadOnlyList<Permission>>([.. s.Permissions.Values
                .Where(p => p.ProjectId == projectId && (!openOnly || p.IsOpen()) && (team is null || p.Team == team) && (agent is null || p.Agent == agent))
                .OrderByDescending(p => p.Id, StringComparer.Ordinal).Take(limit)]);
        Task<IReadOnlyList<Permission>> IPermissionRepository.ListOpenAsync() =>
            R<IReadOnlyList<Permission>>([.. s.Permissions.Values.Where(p => p.IsOpen()).OrderBy(p => p.Id, StringComparer.Ordinal)]);

        public IUsageRepository Usage => this;
        public Task<UsagePolicy> PolicyAsync(string project, string agent) => R(s.Policies.GetValueOrDefault((project, agent)) ?? new());
        public Task SavePolicyAsync(string project, string agent, UsagePolicy policy)
        {
            s.Policies[(project, agent)] = policy;
            return Task.CompletedTask;
        }
        public Task<List<(string Scope, UsageHold Hold)>> HoldsAsync(string project) =>
            R(s.Holds.Where(x => x.Key.Item1 == project).Select(x => (x.Key.Item2, x.Value)).ToList());
        public Task HoldAsync(string project, string scope, UsageHold hold)
        {
            s.Holds[(project, scope, hold.Reason)] = hold;
            return Task.CompletedTask;
        }
        public Task ClearAsync(string project, string scope, string reason)
        {
            s.Holds.Remove((project, scope, reason));
            return Task.CompletedTask;
        }
        public Task<UsageAttempt?> FindAsync(string project, string id) => R(s.Attempts.GetValueOrDefault((project, id)));
        public Task<UsageAttempt?> OpenAsync(string project, string agent) =>
            R<UsageAttempt?>(s.Attempts.FirstOrDefault(x => x.Key.Item1 == project && x.Value.Agent == agent && x.Value.Finish is null).Value);
        public Task SaveAsync(string project, UsageAttempt attempt)
        {
            s.Attempts[(project, attempt.Id)] = attempt;
            return Task.CompletedTask;
        }
        public Task<List<UsageAttempt>> WindowAsync(string project, DateTimeOffset since) =>
            R(s.Attempts.Where(x => x.Key.Item1 == project && x.Value.Finish?.CompletedAt >= since).Select(x => x.Value).ToList());
        public Task<UsageSession?> SessionAsync(string project, string agent, string provider, string session) =>
            R(s.Sessions.GetValueOrDefault((project, agent, provider, session)));
        public Task<List<UsageSession>> LatestAsync(string project) =>
            R(s.Latest.Where(x => x.Key.Item1 == project).Select(x => x.Value).ToList());
        public Task SaveSessionAsync(string project, UsageSession session)
        {
            s.Latest[(project, session.Agent)] = s.Sessions[(project, session.Agent, session.Provider, session.Session)] = session;
            return Task.CompletedTask;
        }
        public Task RetireLatestAsync(string project, string agent)
        {
            s.Latest.Remove((project, agent));
            return Task.CompletedTask;
        }

        public IRunnerLogRepository RunnerLog => this;
        Task<IReadOnlyList<RunnerLogLineDto>> IRunnerLogRepository.AppendLinesAsync(string projectId, string agent,
            IReadOnlyList<RunnerLogLineDto> lines, int keep)
        {
            if (!s.RunnerLines.TryGetValue((projectId, agent), out var list))
            {
                s.RunnerLines[(projectId, agent)] = list = [];
            }
            var seq = list.Count == 0 ? 0 : list.Max(l => l.Seq);
            var stored = new List<RunnerLogLineDto>();
            foreach (var line in lines)
            {
                var withSeq = line with { Seq = ++seq };
                list.Add(withSeq);
                stored.Add(withSeq);
            }
            list.RemoveAll(l => l.Seq <= seq - keep);
            return R<IReadOnlyList<RunnerLogLineDto>>(stored);
        }
        Task<IReadOnlyList<RunnerLogLineDto>> IRunnerLogRepository.ListLinesAsync(string projectId, string agent, long after, int limit) =>
            R<IReadOnlyList<RunnerLogLineDto>>([.. (s.RunnerLines.GetValueOrDefault((projectId, agent)) ?? [])
                .Where(l => l.Seq > after).OrderBy(l => l.Seq).Take(limit)]);
        Task IRunnerLogRepository.UpsertTurnsAsync(string projectId, string agent, DateTimeOffset runnerStartedAt,
            IReadOnlyList<RunnerTurnDto> turns, int keep)
        {
            foreach (var t in turns)
            {
                s.RunnerTurns[(projectId, agent, runnerStartedAt, t.Turn)] = t with { RunnerStartedAt = runnerStartedAt };
            }
            var mine = s.RunnerTurns.Where(p => p.Key.Item1 == projectId && p.Key.Item2 == agent)
                .OrderByDescending(p => p.Value.StartedAt).ThenByDescending(p => p.Key.Item3).ThenByDescending(p => p.Key.Item4)
                .Skip(keep).Select(p => p.Key).ToList();
            foreach (var key in mine)
            {
                s.RunnerTurns.Remove(key);
            }
            return Done;
        }
        Task<IReadOnlyList<RunnerTurnDto>> IRunnerLogRepository.ListTurnsAsync(string projectId, string agent, int limit) =>
            R<IReadOnlyList<RunnerTurnDto>>([.. s.RunnerTurns.Where(p => p.Key.Item1 == projectId && p.Key.Item2 == agent)
                .OrderByDescending(p => p.Value.StartedAt).ThenByDescending(p => p.Key.Item3).ThenByDescending(p => p.Key.Item4)
                .Take(limit).Select(p => p.Value)]);
        Task<bool> IRunnerLogRepository.HasAnyAsync(string projectId, string agent) =>
            R((s.RunnerLines.GetValueOrDefault((projectId, agent))?.Count ?? 0) > 0
                || s.RunnerTurns.Keys.Any(k => k.Item1 == projectId && k.Item2 == agent));

        public ICommentRepository Comments => this;
        Task ICommentRepository.InsertAsync(TaskComment comment) { s.Comments.Add((comment.ProjectId, comment.Id), comment); return Done; }
        Task<IReadOnlyList<TaskComment>> ICommentRepository.ListAsync(string projectId, string taskId) =>
            R<IReadOnlyList<TaskComment>>([.. s.Comments.Values
                .Where(c => c.ProjectId == projectId && c.TaskId == taskId)
                .OrderBy(c => c.Id, StringComparer.Ordinal)]);
        Task<IReadOnlyDictionary<string, int>> ICommentRepository.CountByTaskAsync(string projectId) =>
            R<IReadOnlyDictionary<string, int>>(s.Comments.Values
                .Where(c => c.ProjectId == projectId)
                .GroupBy(c => c.TaskId, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal));

        public IProjectRepository Projects => this;
        public ITeamRepository Teams => this;
        public ISessionRepository Sessions => this;
        public Task<IReadOnlyList<SessionDto>> ListSessionsAsync(string project) =>
            R<IReadOnlyList<SessionDto>>([.. Live(project), .. s.Revoked.Values.Where(r => r.Project == project).Select(r => r.Session)]);
        private IEnumerable<SessionDto> Live(string project) =>
            s.Tokens.Where(t => t.Value.ProjectId == project).GroupBy(t => s.Device[t.Key])
                .Select(g => new SessionDto(g.Key,g.First().Value.Kind != TokenKind.Session ? "board" :
                    g.First().Value.Agent == "human" ? "human" : "agent",g.First().Value.Agent,g.Max(t => t.Value.ExpiresAt)!.Value,null));
        public Task RevokeSessionAsync(string project, string id, DateTimeOffset now) =>
            RevokeWhere(project,now,t => s.Device[t.Key] == id);
        private Task RevokeWhere(string project, DateTimeOffset now,
            Func<KeyValuePair<string,(string ProjectId, string Agent, TokenKind Kind, DateTimeOffset At, DateTimeOffset? ExpiresAt)>,bool> match)
        {
            var before = Live(project).ToArray();
            foreach (var t in s.Tokens.Where(t => t.Value.ProjectId == project && match(t)).ToArray())
                s.Tokens.Remove(t.Key);
            var left = Live(project).Select(x => x.Id).ToHashSet();
            foreach (var gone in before.Where(x => !left.Contains(x.Id)))
                s.Revoked[gone.Id] = (project,gone with { ExpiresAt = now, RevokedAt = now });
            return Done;
        }
        public Task<bool> RotateAsync(string? project, string oldHash, string newHash, DateTimeOffset now, DateTimeOffset expires)
        {
            if (project == null && s.Admin is { } admin && admin.Hash == oldHash && admin.Expires > now)
            {
                s.Admin = (newHash,expires);
                return R(true);
            }
            if (!s.Tokens.TryGetValue(oldHash,out var t) || t.ProjectId != project || t.Kind != TokenKind.Session || t.ExpiresAt <= now)
                return R(false);
            s.Tokens.Remove(oldHash);
            s.Tokens[newHash] = (t.ProjectId,t.Agent,t.Kind,t.At,expires);
            s.Device[newHash] = s.Device[oldHash];
            return R(true);
        }
        public IAdmissionRepository Admission => this;
        public Task SetAdminAsync(string hash, DateTimeOffset expires)
        {
            s.Admin = (hash, expires);
            return Done;
        }
        public Task<bool> IsAdminAsync(string hash, DateTimeOffset now) =>
            R(s.Admin is { } admin && admin.Hash == hash && admin.Expires > now);
        public Task AddInviteAsync(string project, string hash, InvitationRequest binding, DateTimeOffset expires)
        {
            s.Invitations.Add(hash,(project,binding,expires));
            return Done;
        }
        public Task InvalidateInvitesAsync(string project, DateTimeOffset now)
        {
            foreach (var item in s.Invitations.Where(x => x.Value.Project == project).ToArray())
                s.Invitations.Remove(item.Key);
            return Done;
        }
        public Task<bool> ConsumeAsync(string project, string hash, InvitationRequest binding, DateTimeOffset now)
        {
            if (!s.Invitations.TryGetValue(hash, out var i) || i.Project != project || i.Binding != binding || i.Expires <= now)
                return R(false);
            foreach (var item in s.Invitations.Where(x => x.Value.Project == project && x.Value.Binding.Name == binding.Name).ToArray())
                s.Invitations.Remove(item.Key);
            return R(true);
        }
        public Task<bool> HasSessionAsync(string project, string name, DateTimeOffset now) =>
            R(s.Tokens.Values.Any(t => t.ProjectId == project && t.Agent == name && t.Kind == TokenKind.Session &&
                (t.ExpiresAt == null || t.ExpiresAt > now)));
        public IAgentRepository Agents => this;
        public IMessageRepository Messages => this;
        public ITaskRepository Tasks => this;
        public IContractRepository Contracts => this;
        public IReservationRepository Reservations => this;
        public IEventRepository Events => this;

        private static Task Done => Task.CompletedTask;
        private static Task<T> R<T>(T value) => Task.FromResult(value);

        // Projects
        Task IProjectRepository.InsertAsync(Project project) { s.Projects.Add(project.Id, project); return Done; }
        Task IProjectRepository.UpdateAsync(Project project) { s.Projects[project.Id] = project; return Done; }
        Task<Project?> IProjectRepository.GetAsync(string projectId) => R(s.Projects.GetValueOrDefault(projectId));
        public Task<Project?> FindByNameAsync(string name) =>
            R(s.Projects.Values.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)));
        Task<IReadOnlyList<Project>> IProjectRepository.ListAsync() =>
            R<IReadOnlyList<Project>>([.. s.Projects.Values.OrderBy(p => p.Id, StringComparer.Ordinal)]);

        // Teams
        Task ITeamRepository.InsertAsync(Team team) { s.Teams.Add((team.ProjectId, team.Name), team); return Done; }
        Task ITeamRepository.UpdateAsync(Team team) { s.Teams[(team.ProjectId, team.Name)] = team; return Done; }
        Task<Team?> ITeamRepository.GetAsync(string projectId, string name) => R(s.Teams.GetValueOrDefault((projectId, name)));
        Task<IReadOnlyList<Team>> ITeamRepository.ListAsync(string projectId) =>
            R<IReadOnlyList<Team>>([.. s.Teams.Values.Where(t => t.ProjectId == projectId).OrderBy(t => t.Name, StringComparer.Ordinal)]);

        // Agents
        Task IAgentRepository.InsertAsync(Agent agent)
        {
            s.Agents.Add((agent.ProjectId, agent.Name), agent);
            return AddTokenAsync(agent.ProjectId,agent.Name,agent.TokenHash,agent.JoinedAt);
        }
        public Task AddTokenAsync(string projectId, string agent, string tokenHash, DateTimeOffset at, TokenKind kind = TokenKind.Session,
            DateTimeOffset? expiresAt = null, string? sessionId = null)
        {
            s.Device[tokenHash] = sessionId ?? Guid.NewGuid().ToString("N");
            s.Tokens[tokenHash] = (projectId, agent, kind, at, expiresAt ?? at.AddDays(kind == TokenKind.Session ? 30 : 1));
            return Done;
        }
        public Task RemoveExpiredTokensAsync(DateTimeOffset now)
        {
            foreach (var key in s.Tokens.Where(t => t.Value.ExpiresAt is { } e && e <= now).Select(t => t.Key).ToList())
            {
                s.Tokens.Remove(key);
            }
            return Done;
        }
        public Task RevokeTokensAsync(string projectId, string agent, DateTimeOffset at, TokenKind? kind = null) =>
            RevokeWhere(projectId,at,t => t.Value.Agent == agent && (kind is null || t.Value.Kind == kind));
        Task IAgentRepository.UpdateAsync(Agent agent) { s.Agents[(agent.ProjectId, agent.Name)] = agent; return Done; }
        Task<Agent?> IAgentRepository.GetAsync(string projectId, string name) => R(s.Agents.GetValueOrDefault((projectId, name)));
        Task<IReadOnlyList<Agent>> IAgentRepository.ListAsync(string projectId, string? team) =>
            R<IReadOnlyList<Agent>>([.. s.Agents.Values
                .Where(a => a.ProjectId == projectId && (team is null || a.Team == team))
                .OrderBy(a => a.Name, StringComparer.Ordinal)]);
        public Task<TokenMatch?> FindByTokenHashAsync(string projectId, string tokenHash) =>
            R(s.Tokens.TryGetValue(tokenHash, out var t) && t.ProjectId == projectId && s.Agents.TryGetValue((projectId, t.Agent), out var a)
                ? new TokenMatch(a, t.Kind, t.At, t.ExpiresAt) : null);
        public Task<string?> FindProjectOfTokenAsync(string tokenHash) =>
            R(s.Tokens.TryGetValue(tokenHash, out var t) ? t.ProjectId : null);

        // Messages
        Task IMessageRepository.InsertAsync(Message message)
        {
            s.Messages.Add((message.ProjectId, message.Id), message);
            foreach (var r in message.Recipients)
            {
                s.Receipts[(message.ProjectId, message.Id, r)] = new Receipt(message.ProjectId, message.Id, r, null, null, message.NoWake);
            }
            return Done;
        }
        Task<Message?> IMessageRepository.GetAsync(string projectId, string messageId) =>
            R(s.Messages.GetValueOrDefault((projectId, messageId)));
        public Task<Message?> FindByIdempotencyKeyAsync(string projectId, string from, string idempotencyKey) =>
            R(s.Messages.Values.FirstOrDefault(m => m.ProjectId == projectId && m.From == from && m.IdempotencyKey == idempotencyKey));
        public Task<IReadOnlyList<InboxItem>> ListForRecipientAsync(string projectId, string agent, bool unackedOnly) =>
            R<IReadOnlyList<InboxItem>>([.. s.Receipts.Values
                .Where(r => r.ProjectId == projectId && r.Agent == agent && (!unackedOnly || r.AckedAt is null))
                .Select(r => new InboxItem(s.Messages[(projectId, r.MessageId)], r))
                .OrderBy(i => i.Message.Id, StringComparer.Ordinal)]);
        public Task<int> CountUnackedAsync(string projectId, string agent) =>
            R(s.Receipts.Values.Count(r => r.ProjectId == projectId && r.Agent == agent && r.AckedAt is null));
        public Task<IReadOnlyDictionary<string, int>> CountUnackedByAgentAsync(string projectId) =>
            R<IReadOnlyDictionary<string, int>>(s.Receipts.Values
                .Where(r => r.ProjectId == projectId && r.AckedAt is null)
                .GroupBy(r => r.Agent)
                .ToDictionary(g => g.Key, g => g.Count()));
        public Task MarkDeliveredAsync(string projectId, string agent, IReadOnlyList<string> messageIds, DateTimeOffset at)
        {
            foreach (var id in messageIds)
            {
                if (s.Receipts.TryGetValue((projectId, id, agent), out var r) && r.DeliveredAt is null)
                {
                    s.Receipts[(projectId, id, agent)] = r with { DeliveredAt = at };
                }
            }
            return Done;
        }
        public Task<IReadOnlyList<string>> AckAsync(string projectId, string agent, IReadOnlyList<string> messageIds, DateTimeOffset at)
        {
            var acked = new List<string>();
            foreach (var id in messageIds.Distinct())
            {
                if (s.Receipts.TryGetValue((projectId, id, agent), out var r) && r.AckedAt is null)
                {
                    s.Receipts[(projectId, id, agent)] = r with { AckedAt = at, DeliveredAt = r.DeliveredAt ?? at };
                    acked.Add(id);
                }
            }
            return R<IReadOnlyList<string>>(acked);
        }
        public Task<IReadOnlyList<Receipt>> GetReceiptsAsync(string projectId, string messageId) =>
            R<IReadOnlyList<Receipt>>([.. s.Receipts.Values
                .Where(r => r.ProjectId == projectId && r.MessageId == messageId)
                .OrderBy(r => r.Agent, StringComparer.Ordinal)]);
        public Task<IReadOnlyList<Message>> ListThreadAsync(string projectId, string thread) =>
            R<IReadOnlyList<Message>>([.. s.Messages.Values
                .Where(m => m.ProjectId == projectId && m.Thread == thread)
                .OrderBy(m => m.Id, StringComparer.Ordinal)]);
        public Task<IReadOnlyList<Message>> ListRepliesAsync(string projectId, string messageId) =>
            R<IReadOnlyList<Message>>([.. s.Messages.Values
                .Where(m => m.ProjectId == projectId && m.ReplyTo == messageId)
                .OrderBy(m => m.Id, StringComparer.Ordinal)]);

        public Task<IReadOnlyList<Message>> OpenQuestionsToHumanAsync(string projectId, DateTimeOffset now) =>
            R<IReadOnlyList<Message>>([.. s.Messages.Values
                .Where(m => m.ProjectId == projectId && m.Type == MessageType.Question
                    && s.Receipts.ContainsKey((projectId, m.Id, Names.HumanAgent))
                    && (m.ExpiresAt is null || m.ExpiresAt > now)
                    && !s.Messages.Values.Any(a => a.ProjectId == projectId && a.ReplyTo == m.Id
                        && ((a.Type == MessageType.Answer && a.From == Names.HumanAgent)
                            || (a.Type == MessageType.Status && a.From == m.From && a.Body == ExpiryNotice.Body(m.Id)))))
                .OrderBy(m => m.Id, StringComparer.Ordinal)]);

        public Task<IReadOnlyList<Message>> ExpiredQuestionsToAnnounceAsync(DateTimeOffset now) =>
            R<IReadOnlyList<Message>>([.. s.Messages.Values
                .Where(m => m.Type == MessageType.Question && m.ExpiresAt is { } e && e <= now
                    && s.Receipts.ContainsKey((m.ProjectId, m.Id, Names.HumanAgent))
                    && !s.Messages.Values.Any(a => a.ProjectId == m.ProjectId && a.ReplyTo == m.Id
                        && ((a.Type == MessageType.Answer && a.From == Names.HumanAgent)
                            || (a.Type == MessageType.Status && a.From == m.From && a.Body == ExpiryNotice.Body(m.Id))))
                    && !s.Events.Any(ev => ev.ProjectId == m.ProjectId && ev.Kind == EventKinds.QuestionClosed && ev.SubjectId == m.Id))
                .OrderBy(m => m.Id, StringComparer.Ordinal)]);

        public Task<IReadOnlyList<Message>> QueryAsync(string projectId, MessageFilter filter) =>
            R<IReadOnlyList<Message>>([.. s.Messages.Values
                .Where(m => m.ProjectId == projectId
                    && (filter.Agent is null || m.From == (filter.AgentAddress ?? filter.Agent)
                        || s.Receipts.ContainsKey((projectId, m.Id, filter.Agent)))
                    && (filter.Thread is null || m.Thread == filter.Thread)
                    && (filter.Type is null || m.Type == filter.Type)
                    && ((filter.TaskRefs is null && filter.TaskThread is null)
                        || (filter.TaskThread is not null && m.Thread == filter.TaskThread)
                        || (filter.TaskRefs is not null && m.Refs.Any(r => r.Kind == RefKind.Task && filter.TaskRefs.Contains(r.Value))))
                    && (filter.Before is null || string.CompareOrdinal(m.Id, filter.Before) < 0))
                .OrderByDescending(m => m.Id, StringComparer.Ordinal)
                .Take(filter.Limit)]);

        // Tasks
        public Task<int> NextNumberAsync(string projectId) =>
            R(s.Tasks.Values.Where(t => t.ProjectId == projectId).Select(t => t.Number).DefaultIfEmpty(0).Max() + 1);
        Task ITaskRepository.InsertAsync(BoardTask task) { s.Tasks.Add((task.ProjectId, task.Id), task); return Done; }
        public Task<bool> UpdateAsync(BoardTask task, int expectedVersion)
        {
            if (!s.Tasks.TryGetValue((task.ProjectId, task.Id), out var current) || current.Version != expectedVersion)
            {
                return R(false);
            }
            s.Tasks[(task.ProjectId, task.Id)] = task;
            return R(true);
        }
        Task<BoardTask?> ITaskRepository.GetAsync(string projectId, string taskId) => R(s.Tasks.GetValueOrDefault((projectId, taskId)));
        public Task<BoardTask?> GetByNumberAsync(string projectId, int number) =>
            R(s.Tasks.Values.FirstOrDefault(t => t.ProjectId == projectId && t.Number == number));
        public Task<IReadOnlyList<BoardTask>> ListAsync(string projectId, TaskFilter filter) =>
            R<IReadOnlyList<BoardTask>>([.. s.Tasks.Values
                .Where(t => t.ProjectId == projectId
                    && (filter.Status is null || t.Status == filter.Status)
                    && (filter.Assignee is null || t.Assignee == filter.Assignee)
                    && (filter.Team is null || t.Team == filter.Team))
                .OrderBy(t => t.Number)]);
        public Task AddHistoryAsync(TaskHistoryEntry entry) { s.TaskHistory.Add(entry); return Done; }
        public Task<IReadOnlyList<TaskHistoryEntry>> ListHistoryAsync(string projectId, string taskId) =>
            R<IReadOnlyList<TaskHistoryEntry>>([.. s.TaskHistory.Where(h => h.ProjectId == projectId && h.TaskId == taskId)]);
        public Task<IReadOnlyDictionary<string, TaskHistoryEntry>> ListLastStatusChangesAsync(string projectId)
        {
            var last = new Dictionary<string, TaskHistoryEntry>(StringComparer.Ordinal);
            foreach (var h in s.TaskHistory.Where(h => h.ProjectId == projectId && h.IsStatusChange))
            {
                last[h.TaskId] = h;
            }
            return R<IReadOnlyDictionary<string, TaskHistoryEntry>>(last);
        }

        // Contracts
        Task IContractRepository.InsertAsync(Contract contract) { s.Contracts.Add((contract.ProjectId, contract.Name), contract); return Done; }
        Task IContractRepository.UpdateAsync(Contract contract) { s.Contracts[(contract.ProjectId, contract.Name)] = contract; return Done; }
        Task<Contract?> IContractRepository.GetAsync(string projectId, string name) => R(s.Contracts.GetValueOrDefault((projectId, name)));
        Task<IReadOnlyList<Contract>> IContractRepository.ListAsync(string projectId) =>
            R<IReadOnlyList<Contract>>([.. s.Contracts.Values.Where(c => c.ProjectId == projectId).OrderBy(c => c.Name, StringComparer.Ordinal)]);
        public Task InsertVersionAsync(ContractVersion version) { s.ContractVersions.Add((version.ProjectId, version.Name, version.Version), version); return Done; }
        public Task<ContractVersion?> GetVersionAsync(string projectId, string name, int version) =>
            R(s.ContractVersions.GetValueOrDefault((projectId, name, version)));
        public Task SubscribeAsync(string projectId, string name, string agent, DateTimeOffset at) { s.Subscriptions.TryAdd((projectId, name, agent), at); return Done; }
        public Task UnsubscribeAsync(string projectId, string name, string agent) { s.Subscriptions.Remove((projectId, name, agent)); return Done; }
        public Task<IReadOnlyList<string>> ListSubscribersAsync(string projectId, string name) =>
            R<IReadOnlyList<string>>([.. s.Subscriptions.Keys.Where(k => k.Item1 == projectId && k.Item2 == name).Select(k => k.Item3).Order(StringComparer.Ordinal)]);

        // Reservations
        Task IReservationRepository.InsertAsync(FileReservation reservation) { s.Reservations.Add((reservation.ProjectId, reservation.Id), reservation); return Done; }
        Task IReservationRepository.UpdateAsync(FileReservation reservation) { s.Reservations[(reservation.ProjectId, reservation.Id)] = reservation; return Done; }
        Task<FileReservation?> IReservationRepository.GetAsync(string projectId, string id) => R(s.Reservations.GetValueOrDefault((projectId, id)));
        public Task<IReadOnlyList<FileReservation>> ListActiveAsync(string projectId, DateTimeOffset now) =>
            R<IReadOnlyList<FileReservation>>([.. s.Reservations.Values
                .Where(r => r.ProjectId == projectId && r.IsActive(now))
                .OrderBy(r => r.Id, StringComparer.Ordinal)]);

        // Events
        Task IEventRepository.InsertAsync(TeamEvent teamEvent) { s.Events.Add(teamEvent); return Done; }
        Task<IReadOnlyList<TeamEvent>> IEventRepository.ListAsync(string projectId, string? afterId, int limit) =>
            R<IReadOnlyList<TeamEvent>>([.. s.Events
                .Where(e => e.ProjectId == projectId && (afterId is null || string.CompareOrdinal(e.Id, afterId) > 0))
                .OrderBy(e => e.Id, StringComparer.Ordinal)
                .Take(limit)]);
        public Task<string?> LastIdAsync(string projectId) =>
            R(s.Events.Where(e => e.ProjectId == projectId).Select(e => e.Id).Order(StringComparer.Ordinal).LastOrDefault());
    }
}
